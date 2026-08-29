using System.Security.Claims;
using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Features.Incentives;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Commissions;

/// <summary>
/// One beneficiary line: <paramref name="Commission"/> is computed from registrations, while
/// <paramref name="Salary"/> starts from the user's own monthly figure and is adjustable (either
/// direction) at settlement. <paramref name="Amount"/> is what they would be paid.
/// </summary>
public record CommissionPayoutDto(Guid UserId, string UserName, string Role, decimal BookingCount,
    decimal Commission, decimal Salary, decimal Amount);

public record AccountBalanceDto(Guid? TransferMethodId, string Name, decimal Balance);

/// <summary>What is owed right now, who to, and what each account currently holds to pay it from.</summary>
public record PendingCommissionDto(
    decimal TotalCommission,
    decimal TotalSalaries,
    decimal TotalPayable,
    int BookingCount,
    List<CommissionPayoutDto> Payouts,
    List<AccountBalanceDto> Accounts,
    decimal TotalAvailable);

public record CommissionSourceInput(Guid TransferMethodId, decimal Amount);

/// <summary>A manually decided salary for this period; may be negative (net deduction).</summary>
public record SalaryInput(Guid UserId, decimal Amount);

public record SettleCommissionRequest(List<CommissionSourceInput> Sources, string? Note, List<SalaryInput>? Salaries);

public record SettlementSourceDto(string MethodName, decimal Amount, decimal BalanceBefore);
public record SettlementDto(
    Guid Id, string CreatedAt, string BusinessDate, string ByName, string? Note,
    decimal TotalAmount, int BookingCount,
    List<CommissionPayoutDto> Payouts, List<SettlementSourceDto> Sources);

/// <summary>Resolves the salary to pay each beneficiary: the admin's figure, else their default.</summary>
internal static class SalaryResolver
{
    public static decimal For(Guid userId, decimal fallback, List<SalaryInput>? overrides) =>
        overrides?.FirstOrDefault(s => s.UserId == userId) is { } o ? o.Amount : fallback;
}

/// <summary>
/// Running (all-time) balance per payment account: everything received minus everything paid out.
/// Mirrors the daily-closing arithmetic but across all dates, so the settlement screen shows the
/// same numbers the financial pages do.
/// </summary>
public static class AccountBalances
{
    public const string Unassigned = "غير محدد";

    public static async Task<Dictionary<string, decimal>> ComputeAsync(AcademyDbContext db)
    {
        var balances = new Dictionary<string, decimal>();
        void Add(string name, decimal delta)
        {
            var key = string.IsNullOrWhiteSpace(name) ? Unassigned : name;
            balances[key] = balances.TryGetValue(key, out var v) ? v + delta : delta;
        }

        // every account starts from the opening balance it was created with
        foreach (var m in await db.TransferMethods.Select(m => new { m.Name, m.InitialBalance }).ToListAsync())
            Add(m.Name, m.InitialBalance);

        // A booking's PaidAmount accumulates later installments too, so the money attributable to
        // the booking's own account is the down payment = PaidAmount minus its receipted installments.
        var installmentsByBooking = await db.InstallmentPayments
            .Where(p => p.BookingId != null)
            .GroupBy(p => p.BookingId!.Value)
            .Select(g => new { BookingId = g.Key, Sum = g.Sum(p => p.Amount) })
            .ToDictionaryAsync(x => x.BookingId, x => x.Sum);

        foreach (var b in await db.Bookings.Include(b => b.TransferMethod)
                     .Select(b => new { b.Id, Method = b.TransferMethod!.Name, b.PaidAmount }).ToListAsync())
            Add(b.Method ?? Unassigned,
                b.PaidAmount - (installmentsByBooking.TryGetValue(b.Id, out var later) ? later : 0m));

        foreach (var p in await db.InstallmentPayments.Select(p => new { p.TransferMethodName, p.Amount }).ToListAsync())
            Add(p.TransferMethodName ?? Unassigned, p.Amount);

        foreach (var e in await db.Expenses.Select(e => new { e.AccountName, e.Amount }).ToListAsync())
            Add(e.AccountName, -e.Amount);

        foreach (var i in await db.Incomes.Select(i => new { i.AccountName, i.Amount }).ToListAsync())
            Add(i.AccountName, i.Amount);

        return balances;
    }
}

internal static class CommissionCompute
{
    /// <summary>
    /// Everyone's outstanding commission, derived from the SAME incentive rules the leaderboard
    /// uses — a settled booking no longer counts, so a payout run resets the accrual.
    /// </summary>
    public static async Task<PendingCommissionDto> PendingAsync(AcademyDbContext db, List<SalaryInput>? salaries = null)
    {
        var rows = await IncentiveCompute.LeaderboardAsync(db);
        // Commission = fees + tier bonus (earned). Salary is separate and adjustable, so anyone
        // with a salary set appears even in a month where they registered nothing.
        var payouts = rows
            .Select(r =>
            {
                var commission = r.BaseSalary + r.BonusAmount;
                var salary = SalaryResolver.For(r.UserId, r.FixedSalary, salaries);
                return new CommissionPayoutDto(r.UserId, r.FullName, r.Role, r.BookingCount,
                    commission, salary, commission + salary);
            })
            .Where(p => p.Commission != 0 || p.Salary != 0)
            .OrderByDescending(p => p.Amount)
            .ToList();

        var bookingCount = await db.Bookings
            .CountAsync(b => b.CommissionSettlementId == null && b.Status != TraineeStatus.Withdrawn);

        var methods = await db.TransferMethods.ToListAsync();
        var balances = await AccountBalances.ComputeAsync(db);
        var accounts = methods
            .Select(m => new AccountBalanceDto(m.Id, m.Name, balances.TryGetValue(m.Name, out var b) ? b : 0m))
            .OrderByDescending(a => a.Balance)
            .ToList();

        return new PendingCommissionDto(
            payouts.Sum(p => p.Commission),
            payouts.Sum(p => p.Salary),
            payouts.Sum(p => p.Amount),
            bookingCount, payouts, accounts, accounts.Sum(a => a.Balance));
    }
}

public class PendingCommissionEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/commissions/pending", async (AcademyDbContext db) =>
                Results.Ok(await CommissionCompute.PendingAsync(db)))
            .RequireAdmin().WithTags("Commissions");
}

/// <summary>
/// Pays the whole outstanding commission in one operation: the cash is taken out of one or more
/// accounts (each with its own amount), booked as a real expense so the accounts and the daily
/// closing reflect it, and every covered booking is stamped as settled.
/// </summary>
public class SettleCommissionEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/commissions/settle", async (SettleCommissionRequest req, AcademyDbContext db, ClaimsPrincipal me) =>
        {
            // Commissions are always recomputed server-side; only the salaries may come from the
            // client, so the screen can never inflate what was actually earned.
            var pending = await CommissionCompute.PendingAsync(db, req.Salaries);
            if (pending.TotalPayable <= 0)
                return Results.BadRequest(new { error = "لا توجد مستحقات للصرف" });
            if (req.Sources is not { Count: > 0 })
                return Results.BadRequest(new { error = "اختر الحساب/الحسابات التي ستُصرف منها العمولات" });
            if (req.Sources.Any(s => s.Amount <= 0))
                return Results.BadRequest(new { error = "مبلغ كل حساب يجب أن يكون أكبر من صفر" });
            if (req.Sources.Select(s => s.TransferMethodId).Distinct().Count() != req.Sources.Count)
                return Results.BadRequest(new { error = "لا يمكن تكرار نفس الحساب" });

            var methods = await db.TransferMethods.ToListAsync();
            var balances = await AccountBalances.ComputeAsync(db);
            foreach (var s in req.Sources)
            {
                var m = methods.FirstOrDefault(x => x.Id == s.TransferMethodId);
                if (m is null) return Results.BadRequest(new { error = "أحد الحسابات المختارة غير موجود" });
                var available = balances.TryGetValue(m.Name, out var b) ? b : 0m;
                if (s.Amount > available)
                    return Results.BadRequest(new
                    {
                        error = $"رصيد حساب \"{m.Name}\" ({available}) لا يكفي للمبلغ المطلوب ({s.Amount})",
                    });
            }

            var totalFromAccounts = req.Sources.Sum(s => s.Amount);
            if (totalFromAccounts != pending.TotalPayable)
                return Results.BadRequest(new
                {
                    error = $"مجموع المبالغ المسحوبة ({totalFromAccounts}) يجب أن يساوي إجمالي المستحقات ({pending.TotalPayable})",
                });

            var today = DateOnly.FromDateTime(DateTime.Today);
            var settlement = new CommissionSettlement
            {
                BusinessDate = today,
                ByUserId = me.Id(),
                ByName = me.FullName(),
                Note = req.Note,
                TotalAmount = pending.TotalPayable,
                BookingCount = pending.BookingCount,
            };
            foreach (var p in pending.Payouts)
                settlement.Payouts.Add(new CommissionPayout
                {
                    UserId = p.UserId, UserName = p.UserName, BookingCount = p.BookingCount,
                    Commission = p.Commission, Salary = p.Salary, Amount = p.Amount,
                });

            foreach (var s in req.Sources)
            {
                var m = methods.First(x => x.Id == s.TransferMethodId);
                settlement.Sources.Add(new CommissionSource
                {
                    TransferMethodId = m.Id,
                    MethodName = m.Name,
                    Amount = s.Amount,
                    BalanceBefore = balances.TryGetValue(m.Name, out var b) ? b : 0m,
                });
                // real cash leaving the academy — must show up in the ledger and the daily closing
                db.Expenses.Add(new Expense
                {
                    Type = "عمولات ورواتب",
                    Description = "صرف عمولات ورواتب" + (string.IsNullOrWhiteSpace(req.Note) ? "" : $" — {req.Note}"),
                    Amount = s.Amount,
                    Currency = Currency.Egp,
                    TransferMethodId = m.Id,
                    AccountName = m.Name,
                    Date = today,
                    ByUserId = me.Id(),
                });
            }
            db.CommissionSettlements.Add(settlement);

            // stamp every booking whose commission this run pays for (salary-only runs cover none)
            var covered = await db.Bookings
                .Where(b => b.CommissionSettlementId == null && b.Status != TraineeStatus.Withdrawn)
                .ToListAsync();
            foreach (var b in covered) b.CommissionSettlementId = settlement.Id;

            await db.SaveChangesAsync();
            return Results.Ok(await ToDtoAsync(db, settlement.Id));
        }).RequireAdmin().WithTags("Commissions");

    internal static async Task<SettlementDto> ToDtoAsync(AcademyDbContext db, Guid id)
    {
        var s = await db.CommissionSettlements.Include(x => x.Payouts).Include(x => x.Sources)
            .AsNoTracking().FirstAsync(x => x.Id == id);
        return Map(s);
    }

    internal static SettlementDto Map(CommissionSettlement s) => new(
        s.Id,
        s.CreatedAt.ToString("yyyy-MM-dd'T'HH:mm:ss"),
        s.BusinessDate.ToString("yyyy-MM-dd"),
        s.ByName,
        s.Note,
        s.TotalAmount,
        s.BookingCount,
        s.Payouts.OrderByDescending(p => p.Amount)
            .Select(p => new CommissionPayoutDto(p.UserId, p.UserName, "", p.BookingCount,
                p.Commission, p.Salary, p.Amount)).ToList(),
        s.Sources.Select(x => new SettlementSourceDto(x.MethodName, x.Amount, x.BalanceBefore)).ToList());
}

public class CommissionHistoryEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/commissions/history", async (AcademyDbContext db) =>
        {
            var list = await db.CommissionSettlements
                .Include(x => x.Payouts).Include(x => x.Sources)
                .OrderByDescending(x => x.CreatedAt).AsNoTracking().ToListAsync();
            return Results.Ok(list.Select(SettleCommissionEndpoint.Map));
        }).RequireAdmin().WithTags("Commissions");
}
