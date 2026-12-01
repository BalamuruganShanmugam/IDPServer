using BoldIdp.Application.Reviews.Audit;
using Microsoft.Extensions.Options;

namespace BoldIdp.UnitTests.Reviews.Audit;

/// <summary>Deterministic test key for tests that need a signing audit drain. Never used outside tests.</summary>
internal static class TestIntegrity
{
    public static AuditIntegrityService Service { get; } = new(Options.Create(new AuditIntegrityOptions
    {
        ActiveKeyId = "test",
        Keys = { ["test"] = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()) }
    }));
}
