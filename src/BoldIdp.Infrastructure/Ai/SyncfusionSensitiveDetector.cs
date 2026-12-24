using BoldIdp.Application.Ai;
using Syncfusion.AI.Governance;

namespace BoldIdp.Infrastructure.Ai;

/// <summary>
/// <see cref="IAiSensitiveDetector"/> over the Syncfusion AI SDK (<see cref="PresidioAnonymizer"/>): finds email addresses, phone numbers,
/// US SSN, UK national insurance numbers, card numbers, IBANs, MAC addresses and secret-looking tokens. The kind of match
/// (for example <c>EMAIL_ADDRESS</c>) becomes the placeholder label.
/// </summary>
public sealed class SyncfusionSensitiveDetector : IAiSensitiveDetector
{
    public IReadOnlyList<AiSensitiveValue> Detect(string text) =>
        PresidioAnonymizer.DetectEntities(text).Select(e => new AiSensitiveValue(e.EntityType, e.RawValue)).ToList();
}
