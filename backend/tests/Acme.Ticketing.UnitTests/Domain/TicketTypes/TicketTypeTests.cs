using System.Globalization;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.TicketTypes;

namespace Acme.Ticketing.UnitTests.Domain.TicketTypes;

/// <summary>data-model.md "<c>TicketType</c> field rules", through the internal factory the Event aggregate uses.</summary>
public sealed class TicketTypeTests
{
    private static readonly DateTimeOffset Start = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_sets_every_field_and_the_event()
    {
        var eventId = Guid.CreateVersion7();

        var created = TicketType.Create(eventId, Validate(
            name: "General admission",
            description: "Standing area.",
            price: 25m,
            currency: "eur",
            quantity: 300,
            salesStartsAt: Start,
            salesEndsAt: Start.AddDays(1)));

        created.EventId.ShouldBe(eventId);
        created.Name.ShouldBe("General admission");
        created.Description.ShouldBe("Standing area.");
        created.Price.ToString(CultureInfo.InvariantCulture).ShouldBe("25.00");
        created.Currency.ShouldBe("EUR");
        created.Quantity.ShouldBe(300);
        created.SalesStartsAt.ShouldBe(Start);
        created.SalesEndsAt.ShouldBe(Start.AddDays(1));
        created.Id.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public void Name_is_trimmed()
    {
        Validate(name: "  VIP  ").Name.ShouldBe("VIP");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Name_is_required(string? name)
    {
        ShouldFail(() => Validate(name: name!), "name", "Name is required.");
    }

    [Fact]
    public void Name_of_100_is_allowed_and_101_is_refused()
    {
        Validate(name: new string('n', 100)).Name.Length.ShouldBe(100);
        ShouldFail(() => Validate(name: new string('n', 101)), "name", "Name must be at most 100 characters.");
    }

    [Fact]
    public void Description_of_1000_is_allowed_and_1001_is_refused()
    {
        Validate(description: new string('d', 1000)).Description!.Length.ShouldBe(1000);
        ShouldFail(() => Validate(description: new string('d', 1001)), "description", "Description must be at most 1000 characters.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Blank_description_becomes_null(string? description)
    {
        Validate(description: description).Description.ShouldBeNull();
    }

    [Theory]
    [InlineData("XTS")]
    [InlineData("ABC")]
    [InlineData("")]
    public void Unknown_currency_is_refused(string currency)
    {
        ShouldFail(() => Validate(currency: currency), "currency", "Currency must be an ISO 4217 code, for example EUR.");
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("1000000.01")]
    public void Price_out_of_range_is_refused(string price)
    {
        ShouldFail(() => Validate(price: decimal.Parse(price, CultureInfo.InvariantCulture)), "price", "Price must be between 0 and 1000000.");
    }

    [Theory]
    [InlineData("0", "0.00")]
    [InlineData("1000000", "1000000.00")]
    [InlineData("25", "25.00")]
    [InlineData("10.500", "10.50")]
    public void Price_bounds_are_allowed_and_normalized_to_the_currency_scale(string price, string expected)
    {
        Validate(price: decimal.Parse(price, CultureInfo.InvariantCulture)).Price.ToString(CultureInfo.InvariantCulture).ShouldBe(expected);
    }

    [Fact]
    public void Too_many_decimals_for_the_currency_are_refused()
    {
        ShouldFail(() => Validate(price: 10.005m), "price", "EUR prices can have at most 2 decimal places.");
        ShouldFail(() => Validate(price: 10.5m, currency: "JPY"), "price", "JPY prices can't have decimal places.");
        ShouldFail(() => Validate(price: 1.0005m, currency: "KWD"), "price", "KWD prices can have at most 3 decimal places.");
    }

    [Fact]
    public void Zero_decimal_currency_keeps_whole_prices()
    {
        Validate(price: 1500.0m, currency: "jpy").Price.ToString(CultureInfo.InvariantCulture).ShouldBe("1500");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1_000_001)]
    public void Quantity_out_of_range_is_refused(int quantity)
    {
        ShouldFail(() => Validate(quantity: quantity), "quantity", "Quantity must be between 1 and 1000000.");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1_000_000)]
    public void Quantity_bounds_are_allowed(int quantity)
    {
        Validate(quantity: quantity).Quantity.ShouldBe(quantity);
    }

    [Fact]
    public void Sales_end_must_be_after_sales_start()
    {
        ShouldFail(() => Validate(salesStartsAt: Start, salesEndsAt: Start), "salesEndsAt", "Sales end must be after sales start.");
        ShouldFail(() => Validate(salesStartsAt: Start, salesEndsAt: Start.AddMinutes(-1)), "salesEndsAt", "Sales end must be after sales start.");
    }

    [Fact]
    public void Either_sales_time_alone_is_allowed()
    {
        Validate(salesStartsAt: Start).SalesEndsAt.ShouldBeNull();
        Validate(salesEndsAt: Start).SalesStartsAt.ShouldBeNull();
    }

    [Fact]
    public void Sales_times_are_utc_microseconds()
    {
        var values = Validate(salesStartsAt: Start.AddTicks(7).ToOffset(TimeSpan.FromHours(2)), salesEndsAt: Start.AddDays(1).AddTicks(19));

        values.SalesStartsAt.ShouldBe(Start);
        values.SalesStartsAt!.Value.Offset.ShouldBe(TimeSpan.Zero);
        values.SalesEndsAt.ShouldBe(Start.AddDays(1).AddTicks(10));
    }

    [Fact]
    public void Apply_replaces_every_field()
    {
        var ticketType = TicketType.Create(Guid.CreateVersion7(), Validate());

        ticketType.Apply(Validate(name: "VIP", description: "Front row", price: 80m, currency: "USD", quantity: 5, salesStartsAt: Start));

        ticketType.Name.ShouldBe("VIP");
        ticketType.Description.ShouldBe("Front row");
        ticketType.Price.ShouldBe(80m);
        ticketType.Currency.ShouldBe("USD");
        ticketType.Quantity.ShouldBe(5);
        ticketType.SalesStartsAt.ShouldBe(Start);
        ticketType.SalesEndsAt.ShouldBeNull();
    }

    [Fact]
    public void Audit_item_type_is_ticket_type()
    {
        ((IAuditable)TicketType.Create(Guid.CreateVersion7(), Validate())).AuditItemType.ShouldBe("ticket-type");
    }

    private static TicketTypeValues Validate(
        string name = "General admission",
        string? description = null,
        decimal price = 25m,
        string currency = "EUR",
        int quantity = 100,
        DateTimeOffset? salesStartsAt = null,
        DateTimeOffset? salesEndsAt = null) =>
        TicketType.Validate(name, description, price, currency, quantity, salesStartsAt, salesEndsAt);

    private static void ShouldFail(Action action, string field, string message)
    {
        var exception = Should.Throw<DomainValidationException>(action);
        exception.Field.ShouldBe(field);
        exception.Message.ShouldBe(message);
    }
}
