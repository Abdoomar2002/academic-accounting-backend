using AcademyApi.Common;
using AcademyApi.Domain;
using AcademyApi.Features.Users;
using AcademyApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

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

public record SetActualBalanceRequest(DateOnly Date, string MethodName, decimal? Amount, DateOnly? FromDate = null);

public class SetActualBalanceEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/financials/daily-closing/actual", async (SetActualBalanceRequest req, AcademyDbContext db, ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(req.MethodName)) return Results.BadRequest(new { error = "طريقة الدفع مطلوبة" });

            if (req.FromDate > req.Date) return Results.BadRequest(new { error = "The start date must not be after the end date." });

            // Get the current user to check if they're authorized for this method
            var currentUserId = UserMapping.GetUserIdFromClaims(user);
            if (currentUserId == null)
                return Results.Unauthorized();

            var currentUser = await db.Users
                .Include(u => u.AssignedTransferMethods)
                .FirstOrDefaultAsync(u => u.Id == currentUserId);

            if (currentUser == null)
                return Results.NotFound();

            // Check if the method is assigned to the current user (or if user is admin)
            var isAdmin = UserMapping.IsAdminLevel(UserMapping.GetRoleFromClaims(user));
            var methodIsAssigned = !isAdmin && currentUser.AssignedTransferMethods
                .Any(t => t.Name == req.MethodName);

            if (!isAdmin && !methodIsAssigned)
                return Results.Forbid(); // User is not authorized to update this method's balance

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
            // A manager approval writes the official balance and clears its unapproved draft
            // together. Ordinary daily-closing updates omit FromDate and leave drafts alone.
            if (req.Amount is not null && req.FromDate is not null)
            {
                var methodId = await db.TransferMethods
                    .Where(t => t.Name == req.MethodName)
                    .Select(t => (Guid?)t.Id)
                    .FirstOrDefaultAsync();
                if (methodId is not null)
                {
                    var draft = await db.ManagerValidationDrafts.FirstOrDefaultAsync(d =>
                        d.FromDate == req.FromDate && d.ToDate == req.Date && d.TransferMethodId == methodId);
                    if (draft is not null) db.ManagerValidationDrafts.Remove(draft);
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { req.Date, req.MethodName, req.Amount });
        }).RequireAnyUser().WithTags("Financials");
}

    // Manager-specific validation endpoint
    public class GetManagerTransferMethodValidationEndpoint : IEndpoint
    {
        public void Map(IEndpointRouteBuilder app) =>
            app.MapGet("/api/financials/manager-validation", Handle)
                .RequireAnyUser().WithTags("Financials");

        private static async Task<IResult> Handle(AcademyDbContext db, ClaimsPrincipal user, DateOnly? fromDate, DateOnly? toDate)
        {
            var currentUserId = UserMapping.GetUserIdFromClaims(user);
            if (currentUserId == null)
                return Results.Unauthorized();

            // If no dates provided, default to today
            var dayFrom = fromDate ?? DateOnly.FromDateTime(DateTime.Today);
            var dayTo = toDate ?? DateOnly.FromDateTime(DateTime.Today);

            // Ensure fromDate is not after toDate
            if (dayFrom > dayTo)
            {
                // Swap them if fromDate is after toDate
                var temp = dayFrom;
                dayFrom = dayTo;
                dayTo = temp;
            }

            // Get the current user with their assigned transfer methods
            var currentUser = await db.Users
                .Include(u => u.AssignedTransferMethods)
                .FirstOrDefaultAsync(u => u.Id == currentUserId);

            if (currentUser == null)
                return Results.NotFound();
            if (currentUser.Role != Role.Manager)
                return Results.Forbid();

            // If user has no assigned transfer methods, return empty list
            if (!currentUser.AssignedTransferMethods.Any())
                return Results.Ok(new ManagerValidationDto(
                    $"{dayFrom:yyyy-MM-dd}_to_{dayTo:yyyy-MM-dd}",
                    new List<ManagerValidationLineDto>(),
                    0, 0, 0, 0, 0, false, false));

            // Get the IDs of assigned transfer methods
            var assignedMethodIds = currentUser.AssignedTransferMethods.Select(t => t.Id).ToList();

            // Get all transfer methods to map names to categories
            var methods = await db.TransferMethods.ToListAsync();
            var categoryById = methods.ToDictionary(m => m.Id, m => m.Category);
            var nameById = methods.ToDictionary(m => m.Id, m => m.Name);
            var idByName = methods.ToDictionary(m => m.Name, m => m.Id);

            // Initialize accumulators for each assigned method
            var acc = new Dictionary<Guid, (decimal bookings, decimal installs, decimal incoming, decimal outgoing)>();
            foreach (var methodId in assignedMethodIds)
            {
                acc[methodId] = (0, 0, 0, 0);
            }

            // Process bookings (down payments only) for the date range
            var bookings = await db.Bookings.Include(b => b.TransferMethod)
                .Where(b => b.BusinessDate >= dayFrom && b.BusinessDate <= dayTo
                    && b.TransferMethodId.HasValue
                    && assignedMethodIds.Contains(b.TransferMethodId.Value))
                .ToListAsync();

            var bookingIds = bookings.Select(b => b.Id).ToList();
            var installmentsByBooking = await db.InstallmentPayments
                .Where(p => p.BookingId != null && bookingIds.Contains(p.BookingId.Value))
                .GroupBy(p => p.BookingId!.Value)
                .Select(g => new { BookingId = g.Key, Sum = g.Sum(p => p.Amount) })
                .ToDictionaryAsync(x => x.BookingId, x => x.Sum);

            foreach (var b in bookings)
            {
                if (b.TransferMethodId == null) continue;
                var methodId = b.TransferMethodId.Value;
                if (!acc.ContainsKey(methodId)) continue;

                // Calculate down payment for this booking (paid amount minus later installments)
                var downPayment = b.PaidAmount - (installmentsByBooking.TryGetValue(b.Id, out var laterInstallments) ? laterInstallments : 0m);
                var current = acc[methodId];
                acc[methodId] = (current.bookings + downPayment, current.installs, current.incoming, current.outgoing);
            }

            // Process installments received today for the date range
            var installments = await db.InstallmentPayments
                .Where(p => p.PaidOn >= dayFrom && p.PaidOn <= dayTo
                    && p.TransferMethodId.HasValue
                    && assignedMethodIds.Contains(p.TransferMethodId.Value))
                .ToListAsync();

            foreach (var p in installments)
            {
                if (p.TransferMethodId == null) continue;
                var methodId = p.TransferMethodId.Value;
                if (!acc.ContainsKey(methodId)) continue;

                var current = acc[methodId];
                acc[methodId] = (current.bookings, current.installs + p.Amount, current.incoming, current.outgoing);
            }

            // Process incomes for the date range
            var incomes = await db.Incomes
                .Where(i => i.Date >= dayFrom && i.Date <= dayTo
                    && i.TransferMethodId.HasValue
                    && assignedMethodIds.Contains(i.TransferMethodId.Value))
                .ToListAsync();

            foreach (var i in incomes)
            {
                if (i.TransferMethodId == null) continue;
                var methodId = i.TransferMethodId.Value;
                if (!acc.ContainsKey(methodId)) continue;

                var current = acc[methodId];
                acc[methodId] = (current.bookings, current.installs, current.incoming + i.Amount, current.outgoing);
            }

            // Process expenses for the date range
            var expenses = await db.Expenses
                .Where(e => e.Date >= dayFrom && e.Date <= dayTo
                    && e.TransferMethodId.HasValue
                    && assignedMethodIds.Contains(e.TransferMethodId.Value))
                .ToListAsync();

            foreach (var e in expenses)
            {
                if (e.TransferMethodId == null) continue;
                var methodId = e.TransferMethodId.Value;
                if (!acc.ContainsKey(methodId)) continue;

                var current = acc[methodId];
                acc[methodId] = (current.bookings, current.installs, current.incoming, current.outgoing + e.Amount);
            }

            // Use the latest actual balance per account within the selected period. A balance is a
            // point-in-time value, so summing daily entries would be incorrect for a date range.
            var actualRows = await db.DailyActualBalances
                .Where(a => a.Date >= dayFrom && a.Date <= dayTo)
                .OrderByDescending(a => a.Date)
                .ToListAsync();
            var actuals = actualRows
                .Where(a => idByName.TryGetValue(a.MethodName, out var methodId) && assignedMethodIds.Contains(methodId))
                .GroupBy(a => idByName[a.MethodName])
                .ToDictionary(g => g.Key, g => g.First().Amount);

            var drafts = await db.ManagerValidationDrafts.AsNoTracking()
                .Where(d => d.FromDate == dayFrom && d.ToDate == dayTo
                    && assignedMethodIds.Contains(d.TransferMethodId))
                .ToDictionaryAsync(d => d.TransferMethodId, d => d.Amount);

            // Build the validation lines
            var lines = acc.Select(kv =>
            {
                var methodId = kv.Key;
                var (bk, inst, inc, outg) = kv.Value;
                var totalIncoming = bk + inst + inc;
                var system = totalIncoming - outg;
                decimal? actual = actuals.TryGetValue(methodId, out var a) ? a : null;
                decimal? draft = drafts.TryGetValue(methodId, out var enteredDraft) ? enteredDraft : null;
                var diff = actual is null ? 0 : actual.Value - system;
                var status = actual is null ? "pending" :
                    Math.Abs(diff) < 0.01m ? "matched" :
                    diff > 0 ? "surplus" : "deficit";

                return new ManagerValidationLineDto(
                    methodId,
                    nameById.TryGetValue(methodId, out var name) ? name : "غير معروف",
                    categoryById.TryGetValue(methodId, out var category) ? category.ToString() : "أخرى",
                    bk, inst, inc, totalIncoming, outg, system, actual, diff, status, draft);
            })
            .Where(l => l.TotalIncoming != 0 || l.Outgoing != 0 || l.ActualBalance is not null || l.DraftBalance is not null)
            .OrderByDescending(l => l.SystemBalance)
            .ToList();

            var entered = lines.Where(l => l.ActualBalance is not null).ToList();
            var hasMismatch = entered.Any(l => l.Difference != 0);
            // For the date range, we'll show a representative date in the DTO (using fromDate)
            var dto = new ManagerValidationDto(
                dayFrom.ToString("yyyy-MM-dd"),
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

    // DTOs for manager validation
    public record ManagerValidationDto(string Date, List<ManagerValidationLineDto> Lines, decimal TotalIncoming,
        decimal TotalOutgoing, decimal SystemBalance, decimal TotalActual, decimal Difference, bool Balanced, bool HasMismatch);

    public record ManagerValidationLineDto(Guid TransferMethodId, string MethodName, string Category,
        decimal IncomingBookings, decimal IncomingInstallments, decimal IncomingIncomes, decimal TotalIncoming,
        decimal Outgoing, decimal SystemBalance, decimal? ActualBalance, decimal Difference, string Status,
        decimal? DraftBalance);
