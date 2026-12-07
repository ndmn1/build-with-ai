using Acme.Ticketing.Application.Notifications;
using Microsoft.Extensions.Options;
using static Acme.Ticketing.UnitTests.Application.Notifications.NotificationFixtures;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>Research R125: a small renderer with no logic, per-channel escaping, safe fallbacks (FR-1213, FR-1214, FR-1221).</summary>
public sealed class TemplateRendererTests
{
    private readonly FakeTemplateSource _files = new();
    private readonly NotificationOptions _options = NotificationFixtures.NewOptions(o => o.MaxTicketsListed = 3);

    private TemplateRenderer Renderer() =>
        new(new TemplateCatalog(_files), new FakeZones(), Options.Create(_options));

    private static TemplateModel Model(string title = "Summer Fest", IReadOnlyList<TicketLine>? tickets = null) => new(
        "Acme Events", title, new DateTimeOffset(2027, 7, 1, 18, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 7, 1, 23, 0, 0, TimeSpan.Zero),
        "Europe/Berlin", "Main Hall", "ORD-1234", tickets ?? [new TicketLine("General", "CODE-SECRET-123")], null, null);

    [Fact]
    public void Placeholders_are_replaced_in_subject_and_text()
    {
        _files.Files["en/order-paid.email.subject.txt"] = "Tickets for {{eventTitle}} ({{orderReference}})";
        _files.Files["en/order-paid.email.txt"] = "Hello from {{organizerName}}: {{eventTitle}} at {{venue}}, {{ticketCount}} ticket(s).";

        var message = Renderer().Render("order-paid", "email", Tenant, "en", Model());

        message.Subject.ShouldBe("Tickets for Summer Fest (ORD-1234)");
        message.Text.ShouldBe("Hello from Acme Events: Summer Fest at Main Hall, 1 ticket(s).");
    }

    [Fact]
    public void Email_html_is_html_escaped_and_the_text_part_is_not()
    {
        _files.Files["en/order-paid.email.txt"] = "{{eventTitle}}";
        _files.Files["en/order-paid.email.html"] = "<p>{{eventTitle}}</p>";

        var message = Renderer().Render("order-paid", "email", Tenant, "en", Model("<b>Fest & Co</b>"));

        message.Html.ShouldBe("<p>&lt;b&gt;Fest &amp; Co&lt;/b&gt;</p>");
        message.Text.ShouldBe("<b>Fest & Co</b>");
    }

    [Fact]
    public void Subject_and_sms_have_no_line_breaks_or_control_characters_and_sms_is_cut()
    {
        _files.Files["en/order-paid.email.subject.txt"] = "{{eventTitle}}";
        _files.Files["en/order-paid.sms.txt"] = "{{eventTitle}}";
        var title = "Line one\r\nLine two\u0007 " + new string('x', 400);

        var renderer = Renderer();
        var email = renderer.Render("order-paid", "email", Tenant, "en", Model(title));
        var sms = renderer.Render("order-paid", "sms", Tenant, "en", Model(title));

        email.Subject.ShouldNotBeNull().ShouldNotContain("\n");
        email.Subject.ShouldNotContain("\u0007");
        sms.Text.ShouldNotContain("\n");
        sms.Text.ShouldNotContain("\r");
        sms.Text.ShouldNotContain("\u0007");
        sms.Text.Length.ShouldBeLessThanOrEqualTo(TemplateRenderer.SmsMaxLength);
        sms.Html.ShouldBeNull();
        sms.Subject.ShouldBeNull();
    }

    [Fact]
    public void A_template_cannot_run_logic_or_include_anything()
    {
        _files.Files["en/order-paid.email.txt"] = "{{#if x}}A{{/if}} {{> secret}} {{ eventTitle }} {{eventTitle.Length}} {{eventTitle}}";

        var message = Renderer().Render("order-paid", "email", Tenant, "en", Model());

        message.Text.ShouldBe("{{#if x}}A{{/if}} {{> secret}} {{ eventTitle }} {{eventTitle.Length}} Summer Fest");
    }

    [Fact]
    public void An_unknown_placeholder_falls_back_to_the_built_in_default()
    {
        _files.Files["en/order-paid.email.txt"] = "Custom {{nobodyKnowsThis}} text";
        _files.Files["en/order-paid.email.subject.txt"] = "Custom subject {{eventTitle}}";

        var message = Renderer().Render("order-paid", "email", Tenant, "en", Model());

        message.Text.ShouldNotContain("Custom");
        message.Text.ShouldNotContain("{{");
        message.Text.ShouldContain("Summer Fest");
        message.Subject.ShouldBe("Custom subject Summer Fest");
    }

    [Fact]
    public void A_missing_template_file_uses_the_built_in_default_for_every_kind_and_channel()
    {
        var renderer = Renderer();
        var model = Model() with { TicketTypeName = "General", ChangedKinds = ["price"] };

        foreach (var kind in NotificationKinds.All)
        {
            var email = renderer.Render(kind, "email", Tenant, "en", model);
            email.Subject.ShouldNotBeNullOrWhiteSpace(kind);
            email.Text.ShouldNotBeNullOrWhiteSpace(kind);
            email.Text.ShouldNotContain("{{");
            var sms = renderer.Render(kind, "sms", Tenant, "en", model);
            sms.Text.ShouldNotBeNullOrWhiteSpace(kind);
            sms.Text.ShouldNotContain("{{");
        }
    }

    [Fact]
    public void The_lookup_goes_from_the_organizer_file_to_the_language_to_english()
    {
        _files.Files["en/order-paid.email.txt"] = "shipped en";
        var renderer = Renderer();

        renderer.Render("order-paid", "email", Tenant, "fr", Model()).Text.ShouldBe("shipped en");

        _files.Files["fr/order-paid.email.txt"] = "shipped fr";
        renderer.Render("order-paid", "email", Tenant, "fr", Model()).Text.ShouldBe("shipped fr");

        _files.Files[$"organizers/{Tenant}/fr/order-paid.email.txt"] = "organizer fr";
        renderer.Render("order-paid", "email", Tenant, "fr", Model()).Text.ShouldBe("organizer fr");
        renderer.Render("order-paid", "email", Guid.NewGuid(), "fr", Model()).Text.ShouldBe("shipped fr");
    }

    [Fact]
    public void A_language_with_path_characters_is_never_used_to_read_a_file()
    {
        _files.Files["en/order-paid.email.txt"] = "shipped en";

        var message = Renderer().Render("order-paid", "email", Tenant, "../secret", Model());

        message.Text.ShouldBe("shipped en");
        _files.Reads.ShouldAllBe(path => !path.Contains("..", StringComparison.Ordinal));
    }

    [Fact]
    public void The_ticket_list_is_capped_with_a_total()
    {
        _files.Files["en/order-paid.email.txt"] = "{{ticketCount}} tickets:\n{{tickets}}";
        var tickets = Enumerable.Range(1, 5).Select(i => new TicketLine($"Type{i}", $"CODE{i}")).ToList();

        var message = Renderer().Render("order-paid", "email", Tenant, "en", Model(tickets: tickets));

        message.Text.ShouldContain("5 tickets:");
        message.Text.ShouldContain("Type3");
        message.Text.ShouldNotContain("Type4");
        message.Text.ShouldContain("and 2 more");
    }

    [Fact]
    public void Dates_are_shown_in_the_events_time_zone()
    {
        _files.Files["en/order-paid.email.txt"] = "{{eventStarts}} - {{eventEnds}}";

        var message = Renderer().Render("order-paid", "email", Tenant, "en", Model());

        message.Text.ShouldContain("2027-07-01 20:00");
        message.Text.ShouldContain("2027-07-02 01:00");
        message.Text.ShouldContain("Europe/Berlin");
    }

    [Fact]
    public void The_ticket_code_appears_only_in_the_attendee_confirmation()
    {
        _files.Files["en/order-paid.email.txt"] = "{{tickets}}";
        _files.Files["en/order-paid.email.html"] = "{{tickets}}";
        _files.Files["en/alert-order-paid.email.txt"] = "{{tickets}}";
        var renderer = Renderer();

        var confirmation = renderer.Render("order-paid", "email", Tenant, "en", Model());
        var alert = renderer.Render("alert-order-paid", "email", Tenant, "en", Model());

        confirmation.Text.ShouldContain("CODE-SECRET-123");
        confirmation.Html.ShouldNotBeNull().ShouldContain("CODE-SECRET-123");
        alert.Text.ShouldNotContain("CODE-SECRET-123");
        alert.Text.ShouldContain("General");
    }

    [Fact]
    public void A_missing_optional_html_file_gives_no_html_part()
    {
        var message = Renderer().Render("alert-order-paid", "email", Tenant, "en", Model());

        message.Html.ShouldBeNull();
    }
}
