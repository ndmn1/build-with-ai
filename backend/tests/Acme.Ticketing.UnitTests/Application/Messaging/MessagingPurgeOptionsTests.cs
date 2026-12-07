using Acme.Ticketing.Application.Jobs;

namespace Acme.Ticketing.UnitTests.Application.Messaging;

/// <summary>Contracts/settings.md "Jobs:MessagingPurge" (research R120). The job is registered only when messaging is on by feature 012 task T052.</summary>
public sealed class MessagingPurgeOptionsTests
{
    private readonly JobsOptionsValidator _validator = new();

    [Fact]
    public void The_job_is_named_and_has_the_contract_defaults()
    {
        JobsOptions.MessagingPurgeName.ShouldBe("messaging-purge");
        var job = new JobsOptions().MessagingPurge;

        job.Enabled.ShouldBeTrue();
        job.IntervalSeconds.ShouldBe(900);
        job.BatchSize.ShouldBe(5000);
        _validator.Validate(null, new JobsOptions()).Succeeded.ShouldBeTrue();
    }

    [Theory]
    [InlineData(4)]
    [InlineData(86_401)]
    public void An_interval_outside_5_to_86400_fails_naming_the_key(int seconds)
    {
        var options = new JobsOptions { MessagingPurge = { IntervalSeconds = seconds } };

        _validator.Validate(null, options).Failures!.ShouldContain(f => f.Contains("Jobs:MessagingPurge:IntervalSeconds", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100_001)]
    public void A_batch_outside_1_to_100000_fails_naming_the_key(int batch)
    {
        var options = new JobsOptions { MessagingPurge = { BatchSize = batch } };

        _validator.Validate(null, options).Failures!.ShouldContain(f => f.Contains("Jobs:MessagingPurge:BatchSize", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(86_400, 100_000)]
    public void The_edges_are_valid(int seconds, int batch) =>
        _validator.Validate(null, new JobsOptions { MessagingPurge = { IntervalSeconds = seconds, BatchSize = batch } }).Succeeded.ShouldBeTrue();
}
