using Acme.Ticketing.Application.Abstractions;

namespace Acme.Ticketing.UnitTests.Application.Orders;

/// <summary>
/// Runs every transaction's work straight through, whatever its (possibly internal) result type, which an NSubstitute
/// substitute can't do for a generic method; saves and discards are forwarded to <paramref name="recorder"/> so tests can
/// still check them with <c>Received</c>.
/// </summary>
internal sealed class PassThroughUnitOfWork(IUnitOfWork recorder) : IUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => recorder.SaveChangesAsync(cancellationToken);

    public void DiscardChanges() => recorder.DiscardChanges();

    public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken) =>
        work(cancellationToken);

    public Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
        work(cancellationToken);
}
