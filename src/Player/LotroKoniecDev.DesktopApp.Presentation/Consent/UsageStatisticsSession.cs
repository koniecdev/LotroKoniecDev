using LotroKoniecDev.Application.Features.UsageStatistics;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation.Consent;

/// <summary>
/// Ties the usage statistics to the player's consent (spec 0021): nothing reads or writes their file while the box is
/// off, a session starts after the question, and the switch in the settings starts or ends it at once.
/// </summary>
public sealed class UsageStatisticsSession
{
    private readonly ConsentStore _consent;
    private readonly UsageSessionTracker _tracker;
    private readonly InstalledAppVersion _installedVersion;
    private readonly ILogger<UsageStatisticsSession> _logger;
    private bool _isStarted;
    private bool _wasAllowed;

    /// <summary>At start, right after the crash marker was taken, before the question.</summary>
    /// <param name="crashedAt">When the crash this start took happened, or <c>null</c> when it took none.</param>
    public void CloseLastRun(DateTimeOffset? crashedAt)
    {
        if (_consent.AllowsUsageStatistics)
        {
            _tracker.CloseLastRun(crashedAt);
        }
        else
        {
            // A file an earlier run left, or one whose consent ended with new texts.
            _tracker.Forget();
        }
    }

    /// <summary>After the question: starts this run's session when allowed, and follows the switch from then on.</summary>
    public void Start()
    {
        if (_isStarted)
        {
            return;
        }

        _isStarted = true;
        _wasAllowed = _consent.AllowsUsageStatistics;
        _consent.Changed += OnConsentChanged;
        if (_wasAllowed)
        {
            BeginAndSend();
        }
    }

    public void EndCleanly()
    {
        if (_consent.AllowsUsageStatistics)
        {
            _tracker.EndCleanly();
        }
    }

    public UsageStatisticsSession(
        ConsentStore consent,
        UsageSessionTracker tracker,
        InstalledAppVersion installedVersion,
        ILogger<UsageStatisticsSession> logger)
    {
        _consent = consent;
        _tracker = tracker;
        _installedVersion = installedVersion;
        _logger = logger;
    }

    private void OnConsentChanged(object? sender, EventArgs e)
    {
        bool isAllowed = _consent.AllowsUsageStatistics;
        if (isAllowed == _wasAllowed)
        {
            return;
        }

        _wasAllowed = isAllowed;
        if (isAllowed)
        {
            BeginAndSend();
        }
        else
        {
            _tracker.Forget();
        }
    }

    /// <summary>The queue asks the live answer before each send, so a switch turned off stops the next one.</summary>
    private void BeginAndSend()
    {
        _tracker.Begin(_installedVersion.Value);
        _tracker.SendPendingAsync(() => _consent.AllowsUsageStatistics, CancellationToken.None).Forget(_logger);
    }
}
