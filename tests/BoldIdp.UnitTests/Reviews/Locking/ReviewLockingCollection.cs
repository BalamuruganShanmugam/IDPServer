using Xunit;

namespace BoldIdp.UnitTests.Reviews.Locking;

/// <summary>
/// These tests check <see cref="BoldIdp.Application.Reviews.Locking.ReviewLockService.ActiveGateCount"/>, one counter for the whole process. Any
/// other test that locks a review at the same moment changes it, so this collection never runs beside other tests.
/// </summary>
[CollectionDefinition("ReviewLocking", DisableParallelization = true)]
public sealed class ReviewLockingCollection;
