using Acme.Ticketing.Application.Notifications;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>FR-1213: a third channel is a new sender plus templates; the consumer and the dispatcher do not change.</summary>
public sealed class ChannelRegistrationTests
{
    [Fact]
    public void The_registry_lists_every_registered_channel_and_accepts_a_third_one()
    {
        var registry = new ChannelRegistry([new FakeSender("email"), new FakeSender("sms"), new FakeSender("push"), new FakeSender("email")]);

        registry.Channels.ShouldBe(["email", "sms", "push"]);
        registry.IsRegistered("push").ShouldBeTrue();
        registry.IsRegistered("fax").ShouldBeFalse();
        registry.IsRegistered(null).ShouldBeFalse();
    }

    [Fact]
    public async Task The_dispatcher_sends_a_row_of_a_third_channel_through_its_sender_with_no_other_change()
    {
        var push = new FakeSender("push");
        var harness = new DispatcherHarness(null, push);
        harness.Templates.Files["en/test.push.txt"] = "Hello {{organizerName}}";
        var row = harness.Queue("push", "test", "address", toAddress: "device-1");

        await harness.RunAsync();

        push.Sent.Count.ShouldBe(1);
        push.Sent[0].To.ShouldBe("device-1");
        push.Sent[0].Text.ShouldBe("Hello Acme Events");
        harness.Row(row.Id).Status.ShouldBe("sent");
        harness.Email.Sent.ShouldBeEmpty();
    }
}
