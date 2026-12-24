using Xunit;

namespace BoldIdp.UnitTests.Exports;

/// <summary>
/// Tests that let exports and renames compete in a real database. Beside hundreds of other tests a connection can take longer than the
/// application waits for it, and the export is then tried again later, as designed. So this collection never runs beside other tests.
/// </summary>
[CollectionDefinition("DestinationDatabase", DisableParallelization = true)]
public sealed class DestinationDatabaseCollection;
