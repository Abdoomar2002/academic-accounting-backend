namespace AcademyApi.Tests.Infrastructure;

/// <summary>
/// xUnit creates a new test-class instance per test, so a fresh <see cref="ApiFactory"/> field
/// gives every test its own isolated, freshly-seeded database.
/// </summary>
public abstract class IntegrationTestBase : IDisposable
{
    protected readonly ApiFactory Factory = new();

    protected Task<HttpClient> ClientAsAsync(string role) => Factory.ClientAsAsync(role);

    public void Dispose() => Factory.Dispose();
}
