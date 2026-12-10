using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using AgentSpeed.Controls;
using AgentSpeed.Core.Remote;
using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Remote;
using AgentSpeed.Remote;

namespace AgentSpeed.Settings.Remote;

/// <summary>Where <i>Test Connection</i> stands.</summary>
internal enum RemoteTestState
{
    Idle,
    Running,
    Reachable,
    Retrying,
    NeedsUser,
}

/// <summary>Where the WSL distro picker stands (DESIGN 13).</summary>
internal enum DistroListState
{
    NotLoaded,
    Loading,
    Ready,

    /// <summary>No distro to offer, or no <c>wsl.exe</c>.</summary>
    None,
}

/// <summary>
/// The Add / Edit dialog (DESIGN 13): while adding, the kind (SSH or a WSL distro, REMOTE 12); the destination checked as you
/// type (REMOTE 2.1) or the distro picked from the installed ones, the name with the automatic name as its placeholder,
/// Advanced with the relay folder, the host's Claude Code bridge (<i>Host quotas</i>: turning it on asks first, its state
/// under the switch), and <i>Test Connection</i> with its result inline. Save stays disabled while a field is invalid;
/// editing a field clears a test result.
/// </summary>
internal sealed class RemoteHostDialogViewModel : ObservableObject
{
    private readonly RemoteHostsModel _hosts;
    private readonly Localizer _loc;
    private readonly IRemoteHostQuota? _quota;
    private RemoteHostDraft _draft;
    private RemoteBridgeLine _bridge = RemoteBridgeLine.None;
    private bool _destinationEdited;
    private bool _advancedExpanded;
    private RemoteTestState _testState;
    private string _testText = string.Empty;
    private RemoteConnectionTest? _test;
    private DistroListState _distroState;
    private RemoteWslList? _listing;
    private bool _fillingDistros;

    /// <param name="quota">The host's quotas and the bridge's confirmation; null leaves the switch without a state line.</param>
    public RemoteHostDialogViewModel(RemoteHostsModel hosts, Localizer loc, RemoteHost? editing, IRemoteHostQuota? quota = null)
    {
        _hosts = hosts;
        _loc = loc;
        _quota = quota;
        _draft = new RemoteHostDraft(editing);
        _destinationEdited = editing is not null;
        _advancedExpanded = !string.IsNullOrEmpty(editing?.RelayFolder);
        TestCommand = new RelayCommand(RunTest, () => TestUnavailableReason is null && _testState != RemoteTestState.Running);
        ToggleAdvancedCommand = new RelayCommand(() => AdvancedExpanded = !AdvancedExpanded);
        ReconnectCommand = new RelayCommand(() =>
        {
            if (_draft.Original is { } original)
            {
                _quota?.Reconnect(original.Id);
            }
        });
        if (_quota is not null)
        {
            _quota.Changed += RefreshBridge;
        }

        RefreshBridge();
        if (_draft.IsWsl)
        {
            LoadDistros();
        }
    }

    /// <summary>Saved (the dialog closes).</summary>
    public event EventHandler? Saved;

    public ICommand TestCommand { get; }

    public ICommand ToggleAdvancedCommand { get; }

    public ICommand ReconnectCommand { get; }

    public bool IsEditing => _draft.IsEditing;

    public string Title => _draft.Original is { } original
        ? _loc.Format("remote.sheet.edit", _hosts.Document.DisplayName(original.Id) ?? original.AutomaticName)
        : _loc["remote.sheet.add"];

    public string SaveText => _loc[IsEditing ? "remote.save" : "remote.addButton"];

    /// <summary>The kind card shows only while adding: an edited host keeps its kind.</summary>
    public bool ShowsKind => !IsEditing;

    public bool IsSsh
    {
        get => !_draft.IsWsl;
        set
        {
            if (value)
            {
                SetKind(wsl: false);
            }
        }
    }

    public bool IsWsl
    {
        get => _draft.IsWsl;
        set
        {
            if (value)
            {
                SetKind(wsl: true);
            }
        }
    }

    /// <summary>What to type after <c>ssh</c>, or what a WSL host is.</summary>
    public string Body => _loc[_draft.IsWsl ? "win.remote.wsl.body" : "remote.sheet.body"];

    /// <summary>The installed distros in WSL's order (an edited host's distro is kept even when it is gone).</summary>
    public ObservableCollection<string> Distros { get; } = [];

    public string? SelectedDistro
    {
        get => Distros.FirstOrDefault(d => string.Equals(d, _draft.Distro, StringComparison.OrdinalIgnoreCase));
        set
        {
            // Refilling the list makes the drop-down let go of its selection; the draft keeps its distro.
            if (_fillingDistros)
            {
                return;
            }

            var distro = value ?? string.Empty;
            if (string.Equals(distro, _draft.Distro, StringComparison.Ordinal))
            {
                return;
            }

            _draft = _draft with { Distro = distro };
            Changed();
        }
    }

    public bool IsLoadingDistros => _distroState == DistroListState.Loading;

    public bool CanPickDistro => _distroState == DistroListState.Ready;

    /// <summary><c>win.remote.wsl.none</c> under the picker when there is nothing to pick.</summary>
    public string? DistroError => _distroState == DistroListState.None ? _loc["win.remote.wsl.none"] : null;

    public string DistroLoadingText => _loc["win.remote.wsl.loading"];

    public string Destination
    {
        get => _draft.Destination;
        set
        {
            if (value == _draft.Destination)
            {
                return;
            }

            _draft = _draft with { Destination = value };
            _destinationEdited = true;
            Changed();
        }
    }

    public string Name
    {
        get => _draft.Name;
        set
        {
            if (value == _draft.Name)
            {
                return;
            }

            _draft = _draft with { Name = value };
            Changed();
        }
    }

    public string RelayFolder
    {
        get => _draft.RelayFolder;
        set
        {
            if (value == _draft.RelayFolder)
            {
                return;
            }

            _draft = _draft with { RelayFolder = value };
            Changed();
        }
    }

    /// <summary>The destination's problem under the field, once the user typed in it (or while editing a host).</summary>
    public string? DestinationError => !_draft.IsWsl && _destinationEdited && _draft.DestinationIssue is { } issue
        ? RemoteStatusText.FieldError(issue, folder: false, _loc)
        : null;

    public string? NameError => _draft.NameIsTooLong ? _loc.Format("remote.error.tooLong", RemoteHostValidation.NameLimit) : null;

    public string? FolderError => _draft.FolderIssue is { } issue ? RemoteStatusText.FieldError(issue, folder: true, _loc) : null;

    /// <summary>The automatic name the host would get (the name field's placeholder).</summary>
    public string NamePlaceholder => _draft.AutomaticName(_hosts.Document);

    public string DestinationPlaceholder => _loc["remote.destination.placeholder"];

    public string FolderPlaceholder => RemoteHost.DefaultRelayFolder;

    /// <summary>The folder in effect, beside a collapsed Advanced.</summary>
    public string AdvancedSummary => _draft.EffectiveFolder;

    public bool AdvancedExpanded
    {
        get => _advancedExpanded;
        set
        {
            if (Set(ref _advancedExpanded, value))
            {
                OnPropertyChanged(nameof(AdvancedCollapsed));
            }
        }
    }

    public bool AdvancedCollapsed => !_advancedExpanded;

    public bool CanSave => _draft.IsValid && (IsEditing || _hosts.Document.CanAdd);

    /// <summary>
    /// <c>remote.quota.claudeCli</c>, saved with the host. Turning it on asks first: the switch stays off until the
    /// confirmation is accepted; turning it off needs no question.
    /// </summary>
    public bool QuotaClaudeCli
    {
        get => _draft.QuotaClaudeCli;
        set
        {
            if (value == _draft.QuotaClaudeCli)
            {
                return;
            }

            if (!value || _quota is null)
            {
                _draft = _draft with { QuotaClaudeCli = value };
                BridgeChanged();
                return;
            }

            // After the click is handled, so the dialog opens over a settled switch; Cancel puts it back.
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (_quota.ConfirmBridge(BridgeHostName, BridgeSettingsPath))
                {
                    _draft = _draft with { QuotaClaudeCli = true };
                }

                BridgeChanged();
            });
        }
    }

    /// <summary>The host's name in the confirmation's title: its display name, else the name typed or the automatic one.</summary>
    public string BridgeHostName
    {
        get
        {
            if (_draft.Original is { } original)
            {
                return _hosts.Document.DisplayName(original.Id) ?? original.AutomaticName;
            }

            var name = _draft.Name.Trim();
            return name.Length > 0 ? name
                : NamePlaceholder is { Length: > 0 } automatic ? automatic
                : _draft.IsWsl ? _draft.Distro : _draft.CleanDestination;
        }
    }

    /// <summary>The settings file on the host: the one its bridge reported, else Claude Code's default.</summary>
    public string BridgeSettingsPath => _draft.Original is { } original && _quota is not null
        ? RemoteHostQuotaText.SettingsPath(_quota.Of(original.Id))
        : RemoteHostQuotaText.DefaultSettingsPath;

    /// <summary>The bridge's state under the switch, while the saved host and the draft both have it on.</summary>
    public string BridgeText => _bridge.Text;

    public bool ShowsBridge => !_bridge.IsEmpty;

    public RemoteBridgeMark BridgeMark => _bridge.Mark;

    /// <summary>The status line was replaced: Reconnect follows the text.</summary>
    public bool ShowsReconnect => _bridge.Reconnect;

    public string ReconnectGap => _bridge.Reconnect ? "   " : string.Empty;

    public string ReconnectLink => _bridge.Reconnect ? _loc["settings.quota.cli.reconnect"] : string.Empty;

    public string ReconnectText => _loc["settings.quota.cli.reconnect"];

    /// <summary>The dialog closed: it stops following the quotas.</summary>
    public void Detach()
    {
        if (_quota is not null)
        {
            _quota.Changed -= RefreshBridge;
        }

        _listing?.Cancel();
        _listing = null;
    }

    private void RefreshBridge()
    {
        var original = _draft.Original;
        var shown = _quota is not null && original is { QuotaClaudeCli: true } && _draft.QuotaClaudeCli;
        var next = shown
            ? RemoteHostQuotaText.Bridge(_quota!.Of(original!.Id), shown, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), _loc)
            : RemoteBridgeLine.None;
        if (next == _bridge)
        {
            return;
        }

        _bridge = next;
        foreach (var name in new[]
                 {
                     nameof(BridgeText), nameof(ShowsBridge), nameof(BridgeMark), nameof(ShowsReconnect), nameof(ReconnectGap), nameof(ReconnectLink),
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private void BridgeChanged()
    {
        OnPropertyChanged(nameof(QuotaClaudeCli));
        RefreshBridge();
    }

    public RemoteTestState TestState
    {
        get => _testState;
        private set
        {
            if (Set(ref _testState, value))
            {
                OnPropertyChanged(nameof(IsTesting));
                OnPropertyChanged(nameof(HasTestResult));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsTesting => _testState == RemoteTestState.Running;

    public bool HasTestResult => _testState is RemoteTestState.Reachable or RemoteTestState.Retrying or RemoteTestState.NeedsUser;

    /// <summary><c>可以連線 · Linux x86_64</c>, or the sentence the connection would show.</summary>
    public string TestText { get => _testText; private set => Set(ref _testText, value); }

    /// <summary>
    /// Why <i>Test Connection</i> is unavailable: network off (never for a WSL distro, REMOTE 2.3), the distro list still loading
    /// or empty, or the field that is invalid; null when it can run.
    /// </summary>
    public string? TestUnavailableReason =>
        _draft.IsWsl
            ? _draft.DistroIssue is not null ? _loc[IsLoadingDistros ? "win.remote.wsl.loading" : "win.remote.wsl.none"] : FolderReason
            : !_hosts.NetworkEnabled ? _loc["remote.status.networkOff"]
            : _draft.DestinationIssue is { } destination ? RemoteStatusText.FieldError(destination, folder: false, _loc)
            : FolderReason;

    private string? FolderReason => _draft.FolderIssue is { } folder ? RemoteStatusText.FieldError(folder, folder: true, _loc) : null;

    /// <summary>Adds or saves the host; an enabled one connects at once. False when a field is invalid or the list is full.</summary>
    public bool Save()
    {
        _destinationEdited = true;
        OnPropertyChanged(nameof(DestinationError));
        if (!CanSave)
        {
            return false;
        }

        var host = _draft.Host();
        if (IsEditing)
        {
            _hosts.Update(host);
        }
        else if (!_hosts.Add(host))
        {
            return false;
        }

        CancelTest();
        Saved?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void CancelTest()
    {
        _test?.Cancel();
        _test = null;
    }

    private void RunTest()
    {
        if (TestUnavailableReason is not null)
        {
            return;
        }

        CancelTest();
        TestState = RemoteTestState.Running;
        TestText = _loc["remote.test.running"];
        var destination = _draft.CleanDestination;
        RemoteConnectionTest? test = null;
        test = _hosts.StartTest(_draft.Host(), outcome =>
        {
            if (!ReferenceEquals(test, _test))
            {
                return;
            }

            _test = null;
            if (outcome.IsSupported)
            {
                TestText = _loc.Format("remote.test.ok", outcome.System ?? string.Empty);
                TestState = RemoteTestState.Reachable;
            }
            else
            {
                var status = outcome.Failure ?? RemoteStatus.Unreachable;
                TestText = RemoteStatusText.Base(status, destination, _loc);
                TestState = RemoteDots.Of(status) == RemoteDotKind.Attention ? RemoteTestState.NeedsUser : RemoteTestState.Retrying;
            }
        });
        _test = test;
    }

    private void SetKind(bool wsl)
    {
        if (IsEditing || wsl == _draft.IsWsl)
        {
            return;
        }

        _draft = _draft with { IsWsl = wsl };
        OnPropertyChanged(nameof(IsSsh));
        OnPropertyChanged(nameof(IsWsl));
        OnPropertyChanged(nameof(Body));
        if (wsl)
        {
            LoadDistros();
        }

        Changed();
    }

    /// <summary>Lists the installed distros once; the first one not added yet is picked unless a distro is already chosen.</summary>
    private void LoadDistros()
    {
        if (_distroState != DistroListState.NotLoaded)
        {
            return;
        }

        SetDistroState(DistroListState.Loading);
        _listing = _hosts.ListDistros(listing =>
        {
            _listing = null;
            _fillingDistros = true;
            try
            {
                Distros.Clear();
                foreach (var distro in listing.Distros)
                {
                    Distros.Add(distro);
                }

                if (_draft.Original?.WslDistro is { Length: > 0 } saved && !RemoteWsl.Lists(Distros, saved))
                {
                    Distros.Add(saved);
                }
            }
            finally
            {
                _fillingDistros = false;
            }

            SetDistroState(Distros.Count > 0 ? DistroListState.Ready : DistroListState.None);
            if (_draft.Distro.Length == 0 && Distros.Count > 0)
            {
                var added = _hosts.Document.Hosts.Select(h => h.WslDistro).OfType<string>().ToList();
                SelectedDistro = Distros.FirstOrDefault(d => !RemoteWsl.Lists(added, d)) ?? Distros[0];
            }

            OnPropertyChanged(nameof(SelectedDistro));
            Changed();
        });
    }

    private void SetDistroState(DistroListState state)
    {
        _distroState = state;
        OnPropertyChanged(nameof(IsLoadingDistros));
        OnPropertyChanged(nameof(CanPickDistro));
        OnPropertyChanged(nameof(DistroError));
        OnPropertyChanged(nameof(TestUnavailableReason));
        CommandManager.InvalidateRequerySuggested();
    }

    private void Changed()
    {
        if (_testState != RemoteTestState.Idle || _test is not null)
        {
            CancelTest();
            TestState = RemoteTestState.Idle;
            TestText = string.Empty;
        }

        foreach (var name in new[]
                 {
                     nameof(DestinationError), nameof(NameError), nameof(FolderError), nameof(NamePlaceholder), nameof(AdvancedSummary),
                     nameof(CanSave), nameof(TestUnavailableReason),
                 })
        {
            OnPropertyChanged(name);
        }

        CommandManager.InvalidateRequerySuggested();
    }
}
