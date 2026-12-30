namespace BoldIdp.Domain.Integrations;

/// <summary>The destination was saved by someone else after the caller read it.</summary>
public sealed class DestinationChangedException() : InvalidOperationException("Concurrency conflict: destination has been modified.");
