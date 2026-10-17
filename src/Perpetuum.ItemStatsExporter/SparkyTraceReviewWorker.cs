using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Perpetuum.ItemStatsExporter;

internal sealed class SparkyTraceReviewWorker : BackgroundService
{
    private static readonly JsonSerializerOptions DiagnosisJsonOptions = CreateDiagnosisJsonOptions();
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CapacityDelay = TimeSpan.FromSeconds(1);
    private readonly SparkyTraceStore _store;
    private readonly SparkyTraceReviewService _reviewService;
    private readonly ISparkyTraceReviewAnalyzer _analyzer;
    private readonly SparkyConcurrencyLimiter _limiter;
    private readonly int _globalConcurrencyLimit;
    private readonly ILogger<SparkyTraceReviewWorker> _logger;

    public SparkyTraceReviewWorker(
        SparkyTraceStore store,
        SparkyTraceReviewService reviewService,
        ISparkyTraceReviewAnalyzer analyzer,
        SparkyConcurrencyLimiter limiter,
        int globalConcurrencyLimit,
        ILogger<SparkyTraceReviewWorker> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _reviewService = reviewService ?? throw new ArgumentNullException(nameof(reviewService));
        _analyzer = analyzer ?? throw new ArgumentNullException(nameof(analyzer));
        _limiter = limiter ?? throw new ArgumentNullException(nameof(limiter));
        if (globalConcurrencyLimit < 1)
            throw new ArgumentOutOfRangeException(nameof(globalConcurrencyLimit));
        _globalConcurrencyLimit = globalConcurrencyLimit;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _store.RecoverInterruptedRunsAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            _logger.LogWarning("Sparky trace review recovery failed; queued reviews will remain available for a later retry.");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                bool processed = await ProcessQueuedRunsOnceAsync(stoppingToken).ConfigureAwait(false);
                if (!processed)
                    await Task.Delay(IdleDelay, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                _logger.LogWarning("Sparky trace review worker could not advance a persisted run; it will retry after a short delay.");
                try
                {
                    await Task.Delay(IdleDelay, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    internal async Task<bool> ProcessQueuedRunsOnceAsync(CancellationToken cancellationToken = default)
    {
        var queued = new List<SparkyReviewRun>();
        foreach (SparkyApiProfile profile in Enum.GetValues<SparkyApiProfile>())
        {
            IReadOnlyList<SparkyReviewRun> runs = await _store.GetReviewRunsAsync(profile, 100, cancellationToken).ConfigureAwait(false);
            queued.AddRange(runs.Where(run => run.Status == SparkyReviewRunStatus.Queued));
        }

        SparkyReviewRun? next = queued.OrderBy(run => run.CreatedAtUtc).ThenBy(run => run.RunId).FirstOrDefault();
        if (next is null)
            return false;

        await ProcessRunAsync(next, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task ProcessRunAsync(SparkyReviewRun queuedRun, CancellationToken stoppingToken)
    {
        SparkyReviewRun? current = await _reviewService.LoadRunAsync(queuedRun.RunId, queuedRun.Profile, stoppingToken).ConfigureAwait(false);
        if (current is null || current.Status != SparkyReviewRunStatus.Queued)
            return;

        IReadOnlyList<SparkyReviewGroup> groups = await _reviewService.LoadGroupsAsync(current.RunId, current.Profile, stoppingToken).ConfigureAwait(false);
        int totalGroups = groups.Count(group => group.Status != "Superseded");
        int completedGroups = groups.Count(group => group.Status is "Diagnosed" or "MetadataOnly");
        if (!_reviewService.IsTargetCurrent(current))
        {
            await _reviewService.UpdateRunAsync(new SparkyReviewRunUpdate(current.RunId, current.Profile,
                SparkyReviewRunStatus.Failed, completedGroups, totalGroups, "dev_target_changed",
                CancelRequested: false, UpdatedAtUtc: DateTimeOffset.UtcNow, StartedAtUtc: DateTimeOffset.UtcNow,
                CompletedAtUtc: DateTimeOffset.UtcNow), stoppingToken).ConfigureAwait(false);
            return;
        }

        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        await _reviewService.UpdateRunAsync(new SparkyReviewRunUpdate(current.RunId, current.Profile,
            SparkyReviewRunStatus.Running, completedGroups, totalGroups, FailureCode: null, CancelRequested: false,
            UpdatedAtUtc: startedAt, StartedAtUtc: startedAt, CompletedAtUtc: null), stoppingToken).ConfigureAwait(false);

        SparkyReviewGroup? activeGroup = null;
        try
        {
            foreach (SparkyReviewGroup group in groups)
            {
                stoppingToken.ThrowIfCancellationRequested();
                current = await _reviewService.LoadRunAsync(queuedRun.RunId, queuedRun.Profile, stoppingToken).ConfigureAwait(false);
                if (current is null)
                    return;
                if (current.CancelRequested)
                {
                    await MarkCancelledAsync(current, completedGroups, totalGroups, stoppingToken).ConfigureAwait(false);
                    return;
                }

                if (group.Status == "Superseded" || group.Status == "Diagnosed")
                    continue;
                if (group.Status == "MetadataOnly")
                {
                    completedGroups++;
                    await SaveProgressAsync(current, completedGroups, totalGroups, stoppingToken).ConfigureAwait(false);
                    continue;
                }
                if (group.Status is not ("Pending" or "Failed"))
                    continue;

                bool acquired = await AcquireBackgroundSlotAsync(current, stoppingToken).ConfigureAwait(false);
                if (!acquired)
                {
                    current = await _reviewService.LoadRunAsync(queuedRun.RunId, queuedRun.Profile, CancellationToken.None).ConfigureAwait(false);
                    if (current is not null && current.CancelRequested)
                        await MarkCancelledAsync(current, completedGroups, totalGroups, CancellationToken.None).ConfigureAwait(false);
                    return;
                }

                try
                {
                    await _reviewService.DeleteCandidatesAsync(group, stoppingToken).ConfigureAwait(false);
                    activeGroup = group with
                    {
                        Status = "Analyzing",
                        Attempt = checked(group.Attempt + 1),
                        DiagnosisJson = null,
                        FailureCode = null,
                        UpdatedAtUtc = DateTimeOffset.UtcNow
                    };
                    await _reviewService.SaveGroupAsync(activeGroup, stoppingToken).ConfigureAwait(false);
                    SparkyReviewAnalyzerInput input = await _reviewService.BuildAnalyzerInputAsync(current, activeGroup, stoppingToken).ConfigureAwait(false);
                    SparkyReviewAnalysisResult analysis;
                    try
                    {
                        analysis = await _analyzer.AnalyzeGroupAsync(input, stoppingToken).ConfigureAwait(false);
                        if (!_reviewService.IsTargetCurrent(current))
                        {
                            await _reviewService.SaveGroupAsync(activeGroup with
                            {
                                Status = "Failed",
                                FailureCode = "dev_target_changed",
                                UpdatedAtUtc = DateTimeOffset.UtcNow
                            }, CancellationToken.None).ConfigureAwait(false);
                            await _reviewService.UpdateRunAsync(new SparkyReviewRunUpdate(current.RunId, current.Profile,
                                SparkyReviewRunStatus.Failed, completedGroups, totalGroups, "dev_target_changed",
                                CancelRequested: false, UpdatedAtUtc: DateTimeOffset.UtcNow, CompletedAtUtc: DateTimeOffset.UtcNow), CancellationToken.None)
                                .ConfigureAwait(false);
                            _logger.LogWarning("Sparky trace review stopped because the active Dev target changed during analysis.");
                            return;
                        }
                        await _reviewService.CreateCandidatesAsync(current, activeGroup, analysis.Candidates, stoppingToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        string failureCode = GetSafeFailureCode(exception);
                        await _reviewService.SaveGroupAsync(activeGroup with
                        {
                            Status = "Failed",
                            FailureCode = failureCode,
                            UpdatedAtUtc = DateTimeOffset.UtcNow
                        }, CancellationToken.None).ConfigureAwait(false);
                        current = await _reviewService.LoadRunAsync(queuedRun.RunId, queuedRun.Profile, CancellationToken.None).ConfigureAwait(false)
                            ?? current;
                        await _reviewService.UpdateRunAsync(new SparkyReviewRunUpdate(current.RunId, current.Profile,
                            SparkyReviewRunStatus.Interrupted, completedGroups, totalGroups, failureCode,
                            CancelRequested: false, UpdatedAtUtc: DateTimeOffset.UtcNow, CompletedAtUtc: null), CancellationToken.None)
                            .ConfigureAwait(false);
                        _logger.LogWarning("Sparky trace review paused with failure code {FailureCode}.", failureCode);
                        return;
                    }

                    string diagnosisJson = JsonSerializer.Serialize(analysis.Diagnosis, DiagnosisJsonOptions);
                    await _reviewService.SaveGroupAsync(activeGroup with
                    {
                        Status = "Diagnosed",
                        DiagnosisJson = diagnosisJson,
                        FailureCode = null,
                        UpdatedAtUtc = DateTimeOffset.UtcNow
                    }, stoppingToken).ConfigureAwait(false);
                    completedGroups++;
                    activeGroup = null;
                    await SaveProgressAsync(current, completedGroups, totalGroups, stoppingToken).ConfigureAwait(false);
                }
                finally
                {
                    _limiter.Release(current.Profile);
                }
            }

            current = await _reviewService.LoadRunAsync(queuedRun.RunId, queuedRun.Profile, stoppingToken).ConfigureAwait(false);
            if (current is null)
                return;
            if (current.CancelRequested)
            {
                await MarkCancelledAsync(current, completedGroups, totalGroups, stoppingToken).ConfigureAwait(false);
                return;
            }
            await _reviewService.UpdateRunAsync(new SparkyReviewRunUpdate(current.RunId, current.Profile,
                SparkyReviewRunStatus.Completed, completedGroups, totalGroups, FailureCode: null, CancelRequested: false,
                UpdatedAtUtc: DateTimeOffset.UtcNow, CompletedAtUtc: DateTimeOffset.UtcNow), stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            if (activeGroup is not null)
            {
                await _reviewService.SaveGroupAsync(activeGroup with
                {
                    Status = "Pending",
                    DiagnosisJson = null,
                    FailureCode = null,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                }, CancellationToken.None).ConfigureAwait(false);
            }
            try
            {
                SparkyReviewRun? latest = await _reviewService.LoadRunAsync(queuedRun.RunId, queuedRun.Profile, CancellationToken.None).ConfigureAwait(false);
                if (latest is not null && latest.Status == SparkyReviewRunStatus.Running)
                    await _reviewService.UpdateRunAsync(new SparkyReviewRunUpdate(latest.RunId, latest.Profile,
                        SparkyReviewRunStatus.Interrupted, completedGroups, totalGroups, "service_stopped",
                        CancelRequested: false, UpdatedAtUtc: DateTimeOffset.UtcNow, CompletedAtUtc: null), CancellationToken.None)
                        .ConfigureAwait(false);
            }
            catch
            {
                _logger.LogWarning("Sparky trace review progress could not be saved during service shutdown.");
            }
            throw;
        }
    }

    private async Task<bool> AcquireBackgroundSlotAsync(SparkyReviewRun run, CancellationToken cancellationToken)
    {
        int profileLimit = _reviewService.GetProfileConcurrencyLimit(run.Profile);
        while (!cancellationToken.IsCancellationRequested)
        {
            SparkyReviewRun? current = await _reviewService.LoadRunAsync(run.RunId, run.Profile, cancellationToken).ConfigureAwait(false);
            if (current is null || current.CancelRequested || current.Status != SparkyReviewRunStatus.Running)
                return false;
            if (_limiter.TryAcquireBackground(run.Profile, profileLimit, _globalConcurrencyLimit))
                return true;
            await Task.Delay(CapacityDelay, cancellationToken).ConfigureAwait(false);
        }
        return false;
    }

    private async Task SaveProgressAsync(SparkyReviewRun run, int completed, int total, CancellationToken cancellationToken) =>
        await _reviewService.UpdateRunAsync(new SparkyReviewRunUpdate(run.RunId, run.Profile,
            SparkyReviewRunStatus.Running, completed, total, UpdatedAtUtc: DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);

    private async Task MarkCancelledAsync(SparkyReviewRun run, int completed, int total, CancellationToken cancellationToken) =>
        await _reviewService.UpdateRunAsync(new SparkyReviewRunUpdate(run.RunId, run.Profile,
            SparkyReviewRunStatus.Cancelled, completed, total, CancelRequested: true, UpdatedAtUtc: DateTimeOffset.UtcNow,
            CompletedAtUtc: DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);

    private static string GetSafeFailureCode(Exception exception) => exception switch
    {
        HttpRequestException => "local_model_unavailable",
        InvalidDataException => "invalid_model_response",
        OperationCanceledException => "local_model_timeout",
        KeyNotFoundException => "trace_evidence_unavailable",
        _ => "analysis_failed"
    };

    private static JsonSerializerOptions CreateDiagnosisJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
