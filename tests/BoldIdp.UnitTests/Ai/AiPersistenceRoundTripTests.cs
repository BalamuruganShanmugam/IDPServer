using BoldIdp.Domain.Ai;
using BoldIdp.Infrastructure.Persistence;
using Xunit;

namespace BoldIdp.UnitTests.Ai;

/// <summary>The database repositories store these types with <see cref="PersistenceSerializer"/>; every field must survive.</summary>
public sealed class AiPersistenceRoundTripTests
{
    private readonly PersistenceSerializer _serializer = new();

    [Fact]
    public void Tenant_settings_round_trip()
    {
        var settings = new TenantAiSettings
        {
            TenantId = Guid.NewGuid(),
            Enabled = true,
            Provider = AiProvider.Custom,
            BaseUrl = "http://10.0.0.5:8000/v1",
            DeploymentName = string.Empty,
            Model = "llama3",
            EncryptedApiKey = "cipher",
            ApiKeyReference = string.Empty,
            LastTestedAtUtc = new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.Zero),
            LastTestSucceeded = true,
            LastTestMessage = "Connected to Custom (OpenAI-compatible) (llama3).",
            LastTestFingerprint = "ABC",
            UpdatedBy = "Asha",
            UpdatedAtUtc = new DateTimeOffset(2026, 12, 14, 9, 31, 0, TimeSpan.Zero),
        };

        var back = (TenantAiSettings)_serializer.Deserialize(_serializer.Serialize(settings), typeof(TenantAiSettings));

        Assert.Equal(_serializer.Serialize(settings), _serializer.Serialize(back));
        Assert.Equal(AiProvider.Custom, back.Provider);
        Assert.Equal(settings.LastTestedAtUtc, back.LastTestedAtUtc);
        Assert.True(back.HasApiKey);
    }

    [Fact]
    public void Usage_day_round_trips()
    {
        var usage = new AiUsageDay
        {
            TenantId = Guid.NewGuid(),
            Day = new DateOnly(2026, 12, 14),
            Provider = AiProvider.Gemini,
            Model = "m",
            Calls = 3,
            InputTokens = 3000,
            OutputTokens = 120,
            Failures = 1,
        };

        var back = (AiUsageDay)_serializer.Deserialize(_serializer.Serialize(usage), typeof(AiUsageDay));

        Assert.Equal(new DateOnly(2026, 12, 14), back.Day);
        Assert.Equal(_serializer.Serialize(usage), _serializer.Serialize(back));
    }
}
