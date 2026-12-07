namespace Acme.Ticketing.Operations;

/// <summary>Entry point. A named class, not top-level statements, so the global <c>Program</c> type stays the API's for the test host.</summary>
internal static class OperationsProgram
{
    // The tool builds service providers and runs one command; it never starts a host (contracts/operations-cli.md).
    private static async Task<int> Main(string[] args)
    {
        var configuration = OperationsServices.BuildConfiguration();
        var app = new OperationsApp(
            () => OperationsServices.Build(configuration, logging => logging.AddOperationsLogging()),
            Console.In,
            Console.Out,
            Console.Error,
            Environment.UserName);
        return await app.RunAsync(args, CancellationToken.None);
    }
}
