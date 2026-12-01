using BoldIdp.Domain.Processing;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class InMemoryProcessingJobRepositoryTests
{
    [Fact]
    public async Task SaveAsync_Should_Persist_Job()
    {
        var repository = new InMemoryProcessingJobRepository();
        var job = CreateJob();

        await repository.SaveAsync(job);

        var saved = await repository.GetAsync(job.JobId);
        Assert.Same(job, saved);
    }

    [Fact]
    public async Task GetAsync_Should_Return_Null_For_Missing_Job()
    {
        var repository = new InMemoryProcessingJobRepository();

        var job = await repository.GetAsync(Guid.NewGuid());

        Assert.Null(job);
    }

    [Fact]
    public async Task GetAllAsync_Should_Return_All_Jobs()
    {
        var repository = new InMemoryProcessingJobRepository();
        var first = CreateJob();
        var second = CreateJob();

        await repository.SaveAsync(first);
        await repository.SaveAsync(second);

        var jobs = await repository.GetAllAsync();

        Assert.Equal(2, jobs.Count);
        Assert.Contains(first, jobs);
        Assert.Contains(second, jobs);
    }

    [Fact]
    public async Task UpdateAsync_Should_Persist_Updated_Job()
    {
        var repository = new InMemoryProcessingJobRepository();
        var job = CreateJob();

        await repository.SaveAsync(job);

        job.Status = "Processing";
        job.CurrentStage = "ClassificationProcessing";
        job.Progress = 50;

        await repository.UpdateAsync(job);

        var updated = await repository.GetAsync(job.JobId);
        Assert.NotNull(updated);
        Assert.Equal("Processing", updated!.Status);
        Assert.Equal("ClassificationProcessing", updated.CurrentStage);
        Assert.Equal(50, updated.Progress);
    }

    [Fact]
    public async Task GetQueuedJobsAsync_Should_Return_Only_Queued_Jobs()
    {
        var repository = new InMemoryProcessingJobRepository();
        var queued = CreateJob();
        var completed = CreateJob();
        completed.Status = "Completed";
        completed.CurrentStage = "ReviewRequired";
        completed.Progress = 100;

        await repository.SaveAsync(queued);
        await repository.SaveAsync(completed);

        var jobs = await repository.GetQueuedJobsAsync();

        Assert.Single(jobs);
        Assert.Contains(queued, jobs);
        Assert.DoesNotContain(completed, jobs);
    }

    private static DocumentProcessingJob CreateJob()
    {
        return new DocumentProcessingJob
        {
            JobId = Guid.NewGuid(),
            DocumentId = Guid.NewGuid(),
            Status = "Queued",
            CurrentStage = "OCRProcessing",
            Progress = 0,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
    }
}
