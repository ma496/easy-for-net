using Backend.External.Email;
using Backend.Features.Tenancy.Core;
using Hangfire;
using Hangfire.Common;
using Hangfire.Storage;

namespace Backend.Tests;

/// <summary>
/// Finds and runs the account mail jobs <see cref="IEmailBackgroundJobs.EnqueueAccountMail"/> stores. No
/// Hangfire worker runs under Testing, so an enqueued job stays in the job store until a test runs it here,
/// the way the worker would.
/// </summary>
public static class AccountMailJobs
{
    /// <summary>The single enqueued account mail job about <paramref name="userId"/>, and its job id.</summary>
    public static (string Id, Job Job) EnqueuedFor(IServiceProvider services, Guid userId)
    {
        var jobs = AllEnqueuedFor(services, userId);
        jobs.Should().ContainSingle("one account mail was asked for this account");
        return jobs[0];
    }

    /// <summary>
    /// The single enqueued account mail job of <paramref name="kind"/> about <paramref name="userId"/> that
    /// is not among <paramref name="seenJobIds"/>, and its job id.
    /// </summary>
    public static (string Id, Job Job) EnqueuedFor(IServiceProvider services, Guid userId, AccountMailKind kind, IReadOnlyCollection<string>? seenJobIds = null)
    {
        var jobs = AllEnqueuedFor(services, userId)
            .Where(entry => entry.Job.Args[1] is AccountMailKind stored && stored == kind && seenJobIds?.Contains(entry.Id) != true)
            .ToList();
        jobs.Should().ContainSingle($"one {kind} mail was asked for this account");
        return jobs[0];
    }

    /// <summary>Every enqueued account mail job about <paramref name="userId"/>, with its job id.</summary>
    public static IReadOnlyList<(string Id, Job Job)> AllEnqueuedFor(IServiceProvider services, Guid userId)
    {
        var monitoring = services.GetRequiredService<JobStorage>().GetMonitoringApi();
        return monitoring.EnqueuedJobs("default", 0, int.MaxValue)
            .Where(entry => entry.Value.Job?.Type == typeof(IAccountMailJob) && entry.Value.Job.Args[0] is Guid id && id == userId)
            .Select(entry => (entry.Key, entry.Value.Job))
            .ToList();
    }

    /// <summary>
    /// The arguments of job <paramref name="jobId"/> read back from the job store, serialized as Hangfire
    /// writes them there and shows them on the dashboard.
    /// </summary>
    public static string StoredArguments(IServiceProvider services, string jobId)
    {
        using var connection = services.GetRequiredService<JobStorage>().GetConnection();
        var data = connection.GetJobData(jobId) ?? throw new InvalidOperationException($"Job {jobId} is not in the job store.");
        data.LoadException.Should().BeNull();
        return InvocationData.SerializeJob(data.Job).Arguments;
    }

    /// <summary>
    /// Runs a stored job the way the Hangfire worker would: in a new DI scope whose tenant context has not
    /// been established, with the arguments the job was stored with.
    /// </summary>
    public static async Task RunAsync(IServiceProvider services, Job job)
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().IsResolved.Should().BeFalse();
        var target = scope.ServiceProvider.GetRequiredService(job.Type);
        await (Task)job.Method.Invoke(target, [.. job.Args])!;
    }

    /// <summary>The first link in a mail body: the value of its first <c>href</c>.</summary>
    public static string LinkIn(string body)
    {
        const string marker = "href=\"";
        var start = body.IndexOf(marker, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, "the message carries a link");
        start += marker.Length;
        return body[start..body.IndexOf('"', start)];
    }
}
