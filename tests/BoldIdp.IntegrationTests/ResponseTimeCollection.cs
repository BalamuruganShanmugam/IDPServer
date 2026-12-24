using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>
/// Tests that check how long a request takes. Other test hosts starting at the same moment take the processor and make a fast request
/// look slow, so this collection never runs beside other tests. The time limits themselves stay as they are.
/// </summary>
[CollectionDefinition("ResponseTime", DisableParallelization = true)]
public sealed class ResponseTimeCollection;
