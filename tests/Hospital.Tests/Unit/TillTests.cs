using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Screens.Api.Contracts;
using Hospital.Screens.Application;
using Hospital.Screens.Domain;

namespace Hospital.Tests.Unit;

/// <summary>
/// The till on the branch node: open, take money, close, extend.
/// </summary>
/// <remarks>
/// hms_shifts is branch-owned and never comes down from the cloud, so until
/// the node kept its own till, "My till" and "Today's sales" could only ever
/// say that none was open. The clock is Kampala's, 10:00 on 22 December 2026,
/// unless a test says otherwise.
/// </remarks>
public static class TillTests
{
    private const string Ts = "2026-12-22 06:00:00";

    private static readonly Caller Cashier = new() { UserId = "u-cash", Username = "cash", Roles = [Role.Cashier] };

    private static readonly Caller Admin = new() { UserId = "u-admin", Username = "admin", Roles = [Role.Admin] };

    public static void Register(TestRegistry tests)
    {
        tests.Add("till", "a cashier opens a day till, and My till shows it", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture, At(10, 0));

            await WriteAsync(service, "shift.open", Cashier, ("opening_float", "20000"));

            var shift = await fixture.Database.QueryOneAsync(
                "SELECT * FROM hms_shifts WHERE user_id = :u",
                new Dictionary<string, object?> { ["u"] = Cashier.UserId });

            Assert.NotNull(shift);
            Assert.Equal("day", shift!["shift_type"]);
            Assert.Equal("2026-12-22", shift["business_date"]);
            Assert.Equal(20000L, shift["opening_float"]);
            Assert.Equal(fixture.BranchId, shift["branch_id"]);

            var till = (await service.ListAsync(new ListQuery { Screen = "till" }, Cashier)).Facts!;
            Assert.True(till.ContainsKey("reconciliation"), "My till still says no till is open.");
        });

        tests.Add("till", "a night till opened after midnight keeps the date the night began", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();

            // 02:00 local on the 23rd is the night shift of the 22nd.
            var service = await ServiceAsync(fixture, new FixedClock(new DateTimeOffset(2026, 12, 22, 23, 0, 0, TimeSpan.Zero)));

            await WriteAsync(service, "shift.open", Cashier);

            var shift = await fixture.Database.QueryOneAsync(
                "SELECT shift_type, business_date FROM hms_shifts WHERE user_id = :u",
                new Dictionary<string, object?> { ["u"] = Cashier.UserId });

            Assert.Equal("night", shift!["shift_type"]);
            Assert.Equal("2026-12-22", shift["business_date"]);
        });

        tests.Add("till", "a second till is refused while one is open", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture, At(10, 0));

            await WriteAsync(service, "shift.open", Cashier);

            var refused = await Assert.ThrowsAsync<ScreenValidationException>(
                () => WriteAsync(service, "shift.open", Cashier));

            Assert.True(refused.Errors["action"].Contains("already have a till open", StringComparison.Ordinal),
                refused.Errors["action"]);
        });

        tests.Add("till", "money is not taken without an open till, and names the till when it is", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture, At(10, 0));

            await fixture.SeedAsync("hms_bills", "b1", 1, Ts, ("bill_no", "BILL-b1"), ("status", "open"));
            await fixture.SeedAsync(
                "hms_bill_items", "b1-1", 1, Ts,
                ("bill_id", "b1"), ("item_type", "service"), ("description", "Consultation"),
                ("quantity", 1), ("unit_price", 10000), ("line_total", 10000), ("line_no", 1));

            var refused = await Assert.ThrowsAsync<ScreenValidationException>(
                () => WriteAsync(service, "bill.pay", Cashier, "b1", ("amount", "4000")));

            Assert.True(refused.Errors["action"].Contains("Open your till", StringComparison.Ordinal),
                refused.Errors["action"]);

            await WriteAsync(service, "shift.open", Cashier, ("opening_float", "1000"));
            await WriteAsync(service, "bill.pay", Cashier, "b1", ("amount", "4000"));

            var shiftId = await OpenShiftAsync(fixture);
            var paid = await fixture.Database.QueryOneAsync(
                "SELECT shift_id FROM hms_payments WHERE bill_id = 'b1'", new Dictionary<string, object?>());

            Assert.Equal(shiftId, paid!["shift_id"]);

            var sales = (await service.ListAsync(new ListQuery { Screen = "pos-summary" }, Cashier)).Facts!;
            Assert.Equal(4000L, sales["cash"]);
        });

        tests.Add("till", "a payment moves the bill's totals and follows the cloud's rules", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture, At(10, 0));

            await fixture.SeedAsync("hms_bills", "b1", 1, Ts, ("bill_no", "BILL-b1"), ("status", "open"));
            await fixture.SeedAsync(
                "hms_bill_items", "b1-1", 1, Ts,
                ("bill_id", "b1"), ("item_type", "service"), ("description", "Consultation"),
                ("quantity", 1), ("unit_price", 10000), ("line_total", 10000), ("line_no", 1));
            await WriteAsync(service, "shift.open", Cashier);

            // Paying more than is owed, and handing over less than is paid, are refused.
            var over = await Assert.ThrowsAsync<ScreenValidationException>(
                () => WriteAsync(service, "bill.pay", Cashier, "b1", ("amount", "12000")));
            Assert.True(over.Errors.ContainsKey("amount"), "an overpayment was not refused on the amount.");

            var short_ = await Assert.ThrowsAsync<ScreenValidationException>(
                () => WriteAsync(service, "bill.pay", Cashier, "b1", ("amount", "4000"), ("tendered", "3000")));
            Assert.True(short_.Errors.ContainsKey("tendered"), "too little cash handed over was not refused.");

            await WriteAsync(service, "bill.pay", Cashier, "b1", ("amount", "4000"), ("tendered", "5000"));

            var payment = await fixture.Database.QueryOneAsync(
                "SELECT received_by, tendered, change_given FROM hms_payments WHERE bill_id = 'b1'",
                new Dictionary<string, object?>());
            Assert.Equal(Cashier.UserId, payment!["received_by"]);
            Assert.Equal(1000L, payment["change_given"]);

            var bill = await fixture.Database.QueryOneAsync(
                "SELECT total, paid, balance, status FROM hms_bills WHERE id = 'b1'", new Dictionary<string, object?>());
            Assert.Equal(10000L, bill!["total"]);
            Assert.Equal(4000L, bill["paid"]);
            Assert.Equal(6000L, bill["balance"]);
            Assert.Equal("partial", bill["status"]);

            await WriteAsync(service, "bill.pay", Cashier, "b1", ("amount", "6000"));

            bill = await fixture.Database.QueryOneAsync(
                "SELECT balance, status FROM hms_bills WHERE id = 'b1'", new Dictionary<string, object?>());
            Assert.Equal(0L, bill!["balance"]);
            Assert.Equal("cleared", bill["status"]);

            var settled = await Assert.ThrowsAsync<ScreenValidationException>(
                () => WriteAsync(service, "bill.pay", Cashier, "b1", ("amount", "1")));
            Assert.Equal("That bill is already settled.", settled.Errors["action"]);
        });

        tests.Add("till", "closing counts the drawer against what the till took", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture, At(10, 0));

            await WriteAsync(service, "shift.open", Cashier, ("opening_float", "10000"));
            var shiftId = await OpenShiftAsync(fixture);

            await fixture.SeedAsync("hms_bills", "b1", 1, Ts, ("bill_no", "BILL-b1"), ("status", "open"));
            await fixture.SeedAsync(
                "hms_payments", "p1", 1, Ts,
                ("receipt_no", "R-1"), ("bill_id", "b1"), ("amount", 7000), ("method", "cash"),
                ("paid_at", Ts), ("shift_id", shiftId));
            await fixture.SeedAsync(
                "hms_expenses", "e1", 1, Ts,
                ("spent_on", "2026-12-22"), ("category", "supplies"), ("description", "Gloves"),
                ("amount", 2000), ("paid_from_shift_id", shiftId), ("recorded_at", Ts));

            // Expected: 10,000 + 7,000 - 2,000 = 15,000. Counted 14,500: short by 500.
            await WriteAsync(service, "shift.close", Cashier, ("counted_cash", "14500"), ("note", "Short"));

            var shift = await fixture.Database.QueryOneAsync(
                "SELECT * FROM hms_shifts WHERE id = :id", new Dictionary<string, object?> { ["id"] = shiftId });

            Assert.True(shift!["closed_at"] is string, "the till was not closed.");
            Assert.Equal(15000L, shift["expected_cash"]);
            Assert.Equal(14500L, shift["counted_cash"]);
            Assert.Equal(-500L, shift["difference"]);

            var alert = await fixture.Database.QueryOneAsync(
                "SELECT title FROM hms_notifications WHERE entity_id = :id",
                new Dictionary<string, object?> { ["id"] = shiftId });
            Assert.Equal("Shift closed short by 500", alert!["title"]);

            var till = (await service.ListAsync(new ListQuery { Screen = "till" }, Cashier)).Facts!;
            Assert.Equal("No till is open for you.", till["till"]);

            var again = await Assert.ThrowsAsync<ScreenValidationException>(
                () => WriteAsync(service, "shift.close", Cashier, ("counted_cash", "0")));
            Assert.Equal("You have no till open.", again.Errors["action"]);
        });

        tests.Add("till", "an administrator extends an open till from the end of its shift", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture, At(10, 0));

            await WriteAsync(service, "shift.open", Cashier);
            var shiftId = await OpenShiftAsync(fixture);

            await WriteAsync(service, "shift.extend", Admin, ("shift_id", shiftId), ("minutes", "90"));

            var shift = await fixture.Database.QueryOneAsync(
                "SELECT extended_until, extended_by FROM hms_shifts WHERE id = :id",
                new Dictionary<string, object?> { ["id"] = shiftId });

            Assert.Equal("2026-12-22 21:30:00", shift!["extended_until"]);
            Assert.Equal(Admin.UserId, shift["extended_by"]);

            var till = (await service.ListAsync(new ListQuery { Screen = "till" }, Cashier)).Facts!;
            Assert.Equal("2026-12-22 21:30", till["mustCloseBy"]);
        });

        tests.Add("till", "a till left open past its shift is closed at the deadline, uncounted, and the admins told", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture, At(10, 0));

            await WriteAsync(service, "shift.open", Cashier, ("opening_float", "10000"));
            var shiftId = await OpenShiftAsync(fixture);

            await fixture.SeedAsync("hms_bills", "b1", 1, Ts, ("bill_no", "BILL-b1"), ("status", "open"));
            await fixture.SeedAsync(
                "hms_payments", "p1", 1, Ts,
                ("receipt_no", "R-1"), ("bill_id", "b1"), ("amount", 7000), ("method", "cash"),
                ("paid_at", Ts), ("shift_id", shiftId));

            // Before the day shift ends at 20:00, nothing is touched.
            var early = await Keeper(fixture, At(19, 59)).CloseOverdueAsync();
            Assert.Equal(0, early.Closed);
            Assert.Equal(1, early.Skipped);

            var late = await Keeper(fixture, At(20, 5)).CloseOverdueAsync();
            Assert.Equal(1, late.Closed);

            var shift = await fixture.Database.QueryOneAsync(
                "SELECT * FROM hms_shifts WHERE id = :id", new Dictionary<string, object?> { ["id"] = shiftId });

            // Closed at the deadline (20:00 Kampala is 17:00 UTC), not when the timer noticed.
            Assert.Equal("2026-12-22 17:00:00", shift!["closed_at"]);
            Assert.Equal(17000L, shift["expected_cash"]);
            Assert.True(shift["counted_cash"] is null, "an uncounted drawer was given a count.");
            Assert.True(shift["difference"] is null, "an uncounted drawer was given a difference.");
            Assert.True(((string)shift["close_note"]!).Contains("not counted", StringComparison.Ordinal), (string)shift["close_note"]!);

            var alert = await fixture.Database.QueryOneAsync(
                "SELECT kind, audience_role FROM hms_notifications WHERE entity_id = :id",
                new Dictionary<string, object?> { ["id"] = shiftId });
            Assert.Equal("shift.auto_closed", alert!["kind"]);
            Assert.Equal("admin", alert["audience_role"]);

            // Once closed it stays closed: a second pass finds nothing.
            var again = await Keeper(fixture, At(20, 6)).CloseOverdueAsync();
            Assert.Equal(0, again.Closed + again.Skipped);
        });

        tests.Add("till", "an extended till is not closed before its extension runs out", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture, At(10, 0));

            await WriteAsync(service, "shift.open", Cashier);
            var shiftId = await OpenShiftAsync(fixture);
            await WriteAsync(service, "shift.extend", Admin, ("shift_id", shiftId), ("minutes", "90"));

            var during = await Keeper(fixture, At(21, 0)).CloseOverdueAsync();
            Assert.Equal(0, during.Closed);

            var after = await Keeper(fixture, At(21, 31)).CloseOverdueAsync();
            Assert.Equal(1, after.Closed);

            var shift = await fixture.Database.QueryOneAsync(
                "SELECT closed_at FROM hms_shifts WHERE id = :id", new Dictionary<string, object?> { ["id"] = shiftId });
            Assert.Equal("2026-12-22 18:30:00", shift!["closed_at"]);
        });

        tests.Add("till", "the till's actions are offered as working on this node", async () =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var service = await ServiceAsync(fixture, At(10, 0));

            var view = await service.ListAsync(new ListQuery { Screen = "till" }, Cashier);

            foreach (var offer in view.Actions)
            {
                if (offer.Key is "shift.open" or "shift.close")
                {
                    Assert.True(offer.Supported, $"{offer.Key} is offered as not working here: {offer.Unsupported}");
                }
            }

            Assert.True(view.Actions.Count >= 2, "My till offers no way to open or close the till.");
        });
    }

    private static Task<WriteResult> WriteAsync(
        ScreenService service,
        string action,
        Caller caller,
        params (string Name, object? Value)[] values) =>
        WriteAsync(service, action, caller, null, values);

    private static Task<WriteResult> WriteAsync(
        ScreenService service,
        string action,
        Caller caller,
        string? id,
        params (string Name, object? Value)[] values)
    {
        var request = new WriteRequest { Action = action, Id = id };

        foreach (var (name, value) in values)
        {
            request.Values[name] = value;
        }

        return service.WriteAsync(request, caller);
    }

    private static async Task<string> OpenShiftAsync(Fixture fixture)
    {
        var row = await fixture.Database.QueryOneAsync(
            "SELECT id FROM hms_shifts WHERE user_id = :u AND closed_at IS NULL",
            new Dictionary<string, object?> { ["u"] = Cashier.UserId });

        return (string)row!["id"]!;
    }

    private static TillKeeper Keeper(Fixture fixture, TimeProvider time) =>
        new(fixture.Database, fixture.Work, fixture.Audit, fixture.BranchId, time);

    /// <summary>A moment on 22 December 2026, Kampala time.</summary>
    private static FixedClock At(int hour, int minute) =>
        new(new DateTimeOffset(2026, 12, 22, hour, minute, 0, TimeSpan.FromHours(3)).ToUniversalTime());

    private static async Task<ScreenService> ServiceAsync(Fixture fixture, TimeProvider time)
    {
        var schema = await SchemaCatalogue.ReadAsync(fixture.Database);
        var planner = new ActionPlanner(DeclarationLoader.Current, schema);

        return new ScreenService(
            fixture.Database,
            fixture.Permits,
            planner,
            new ScreenWriter(
                fixture.Database,
                fixture.Work,
                fixture.Audit,
                planner,
                new NumberSequence(fixture.Database, fixture.Clock),
                fixture.BranchId,
                fixture.BranchCode,
                time),
            schema,
            fixture.BranchId,
            new FactsReader(fixture.Database, fixture.BranchId, time));
    }

    /// <summary>A fixed moment, in a fixed UTC+3 zone.</summary>
    private sealed class FixedClock(DateTimeOffset utc) : TimeProvider
    {
        private static readonly TimeZoneInfo Zone =
            TimeZoneInfo.CreateCustomTimeZone("Test/Kampala", TimeSpan.FromHours(3), "Kampala", "Kampala");

        public override DateTimeOffset GetUtcNow() => utc;

        public override TimeZoneInfo LocalTimeZone => Zone;
    }
}
