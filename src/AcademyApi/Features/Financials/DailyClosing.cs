using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademyApi.Features.Financials;

public record MethodReconciliationDto(string Method, string Category, decimal IncomingBookings,
    decimal IncomingInstallments, decimal IncomingIncomes, decimal TotalIncoming, decimal Outgoing, decimal SystemBalance,
    decimal? ActualBalance, decimal Difference, string Status);

public record DailyClosingDto(string Date, List<MethodReconciliationDto> Lines, decimal TotalIncoming,
    decimal TotalOutgoing, decimal SystemBalance, decimal TotalActual, decimal Difference, bool Balanced, bool HasMismatch);

/// <summary>
/// Financial Reconciliation (Daily Closing): aggregates the day's incoming (bookings + installments)
/// and outgoing (expenses) per payment method, compares the system balance against the manually-entered
/// actual wallet/bank balance, and flags any mismatch.
/// </summary>
public class GetDailyClosingEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/financials/daily-closing", Handle).RequireAdmin().WithTags("Financials");

    private const string Unassigned = "غير محدد";

    private static async Task<IResult> Handle(AcademyDbContext db, DateOnly? date)
    {
        var day = date ?? DateOnly.FromDateTime(DateTime.Today);

        var methods = await db.TransferMethods.ToListAsync();
        var categoryByName = methods.ToDictionary(m => m.Name, m => m.Category);

        var acc = new Dictionary<string, (decimal bookings, decimal installs, decimal outgoing,decimal incoming)>();
        void Ensure(string name)
        {
            if (!acc.ContainsKey(name)) acc[name] = (0, 0, 0, 0);
        }
        foreach (var m in methods) Ensure(m.Name);

        var bookings = await db.Bookings.Include(b => b.TransferMethod)
            .Where(b => b.BusinessDate == day).ToListAsync();

        // Recording an installment increments Booking.PaidAmount AND writes an InstallmentPayment row.
        // PaidAmount therefore accumulates money received on *later* days, so booking it as-is on the
        // registration day double-counts every installment. Book only the down payment received on the
        // registration day = PaidAmount minus everything later receipted as an installment for this booking.
        var bookingIds = bookings.Select(b => b.Id).ToList();
        var installmentsByBooking = await db.InstallmentPayments
            .Where(p => p.BookingId != null && bookingIds.Contains(p.BookingId.Value))
            .GroupBy(p => p.BookingId!.Value)
            .Select(g => new { BookingId = g.Key, Sum = g.Sum(p => p.Amount) })
            .ToDictionaryAsync(x => x.BookingId, x => x.Sum);

        foreach (var b in bookings)
        {
            var name = b.TransferMethod?.Name ?? Unassigned;
            Ensure(name);
            var downPayment = b.PaidAmount - (installmentsByBooking.TryGetValue(b.Id, out var laterInstallments) ? laterInstallments : 0m);
            acc[name] = (acc[name].bookings + downPayment, acc[name].installs, acc[name].outgoing, acc[name].incoming);
        }

        var installments = await db.InstallmentPayments.Where(p => p.PaidOn == day).ToListAsync();
        foreach (var p in installments)
        {
            var name = p.TransferMethodName ?? Unassigned;
            Ensure(name);
            acc[name] = (acc[name].bookings, acc[name].installs + p.Amount, acc[name].outgoing, acc[name].incoming);
        }

        var expenses = await db.Expenses.Where(e => e.Date == day).ToListAsync();
        foreach (var e in expenses)
        {
            var name = e.AccountName.Length == 0 ? Unassigned : e.AccountName;
            Ensure(name);
            acc[name] = (acc[name].bookings, acc[name].installs, acc[name].outgoing + e.Amount, acc[name].incoming);
        }
        var incomes = await db.Incomes.Where(i => i.Date == day).ToListAsync();
        foreach (var i in incomes)
        {
            var name = i.AccountName.Length == 0 ? Unassigned : i.AccountName;
            Ensure(name);
            acc[name] = (acc[name].bookings, acc[name].installs, acc[name].outgoing, acc[name].incoming+i.Amount);
        }

            var actuals = await db.DailyActualBalances.Where(a => a.Date == day)
            .ToDictionaryAsync(a => a.MethodName, a => a.Amount);

        var lines = acc.Select(kv =>
            {
                var (bk, inst, outg,inc) = kv.Value;
                var totalIncoming = bk + inst+ inc;
                var system = totalIncoming - outg;
                decimal? actual = actuals.TryGetValue(kv.Key, out var a) ? a : null;
                var diff = actual is null ? 0 : actual.Value - system;
                var status = actual is null ? "pending" : diff == 0 ? "matched" : diff > 0 ? "surplus" : "deficit";
                var category = categoryByName.TryGetValue(kv.Key, out var c) ? c : PaymentCategory.Other;
                return new MethodReconciliationDto(kv.Key, category.ToString(), bk, inst, inc, totalIncoming, outg,
                    system, actual, diff, status);
            })
            .Where(l => l.TotalIncoming != 0 || l.Outgoing != 0 || l.ActualBalance is not null)
            .OrderByDescending(l => l.SystemBalance)
            .ToList();

        var entered = lines.Where(l => l.ActualBalance is not null).ToList();
        var hasMismatch = entered.Any(l => l.Difference != 0);
        var dto = new DailyClosingDto(
            day.ToString("yyyy-MM-dd"),
            lines,
            lines.Sum(l => l.TotalIncoming),
            lines.Sum(l => l.Outgoing),
            lines.Sum(l => l.SystemBalance),
            lines.Sum(l => l.ActualBalance ?? 0),
            lines.Sum(l => l.Difference),
            entered.Count > 0 && !hasMismatch,
            hasMismatch);
        return Results.Ok(dto);
    }
}

public record SetActualBalanceRequest(DateOnly Date, string MethodName, decimal? Amount);

public class SetActualBalanceEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/financials/daily-closing/actual", async (SetActualBalanceRequest req, AcademyDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(req.MethodName)) return Results.BadRequest(new { error = "طريقة الدفع مطلوبة" });
            var existing = await db.DailyActualBalances
                .FirstOrDefaultAsync(a => a.Date == req.Date && a.MethodName == req.MethodName);
            if (req.Amount is null)
            {
                if (existing is not null) db.DailyActualBalances.Remove(existing);
            }
            else if (existing is null)
            {
                db.DailyActualBalances.Add(new DailyActualBalance { Date = req.Date, MethodName = req.MethodName, Amount = req.Amount.Value });
            }
            else
            {
                existing.Amount = req.Amount.Value;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { req.Date, req.MethodName, req.Amount });
        }).RequireAdmin().WithTags("Financials");
}
