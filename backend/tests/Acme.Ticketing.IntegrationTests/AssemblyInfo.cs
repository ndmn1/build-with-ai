using Acme.Ticketing.IntegrationTests.Infrastructure;

// One PostgreSQL container for the whole run (T03, research R19).
[assembly: AssemblyFixture(typeof(PostgresFixture))]

// The shared container and the Respawn reset are not safe for parallel test classes: one class's reset
// or inserts would break another's counts and race its assertions.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
