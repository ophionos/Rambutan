using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Localization;
using Rambutan.App.Services;
using Rambutan.Core.Diagnostics;
using Rambutan.Spoken.Audiobooks;

namespace Rambutan.App.ViewModels;

/// <summary>
/// The dialog that connects an audiobook server: its address, then the sign-in that the
/// server found there offers. The password is held no longer than its request.
/// </summary>
public partial class ConnectAudiobooksViewModel : ViewModelBase
{
    private readonly AudiobookFeature _feature;
    private readonly ConnectedServer? _again;
    private readonly CancellationTokenSource _closed = new();

    [ObservableProperty] private string _address = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFound), nameof(FoundText), nameof(ShowsPlainWarning), nameof(CanChooseMethod),
        nameof(ShowsPassword), nameof(ShowsKey), nameof(AcceptLabel), nameof(KeyHelp))]
    private FoundServer? _found;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPassword), nameof(ShowsKey))]
    private int _method;

    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private string _apiKey = "";
    [ObservableProperty] private string? _addressError;
    [ObservableProperty] private string? _signInError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditUsername))]
    private bool _isBusy;

    [ObservableProperty] private string _busyText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StorageNote), nameof(IsStorageEncrypted))]
    private CredentialStorage? _storage;

    /// <param name="again">The connected server to sign in to again; null for a new one.</param>
    public ConnectAudiobooksViewModel(AudiobookFeature feature, ConnectedServer? again = null)
    {
        _feature = feature;
        _again = again;
        if (again is not null)
        {
            _address = again.Address.AbsoluteUri.TrimEnd('/');
            _username = again.Username;
        }
        _ = ReadStorageAsync();
    }

    /// <summary>Connected: the dialog closes.</summary>
    public event Action? Succeeded;

    /// <summary>The field to type in next changed: the view moves the focus there.</summary>
    public event Action? FocusMoved;

    public bool IsAgain => _again is not null;
    public string Heading => Strings.Get(IsAgain ? "audiobooks.connect.again" : "audiobooks.connect.title");
    public bool IsFound => Found is not null;
    public bool CanEditUsername => !IsAgain && !IsBusy;
    public bool CanChooseMethod => Found is { TakesPassword: true };
    public bool ShowsPassword => CanChooseMethod && Method == 0;
    public bool ShowsKey => IsFound && !ShowsPassword;

    public string FoundText => Found is not { } found ? ""
        : Strings.Format(found.Version is null ? "audiobooks.connect.foundPlain" : "audiobooks.connect.found",
            ("kind", AudiobookText.KindName(found.Kind)), ("version", found.Version ?? ""),
            ("address", found.Address.AbsoluteUri.TrimEnd('/')));

    public bool ShowsPlainWarning => Found is { IsEncrypted: false };

    public string KeyHelp => Strings.Get(Found?.Kind is AudiobookServerKind.BookOrbit
        ? "audiobooks.connect.keyHelpBookOrbit" : "audiobooks.connect.keyHelpAudiobookshelf");

    public string AcceptLabel => Strings.Get(IsFound ? "common.signIn" : "audiobooks.connect.find");

    public bool IsStorageEncrypted => Storage is not CredentialStorage.PlainFile;

    public string StorageNote => Strings.Get(Storage switch
    {
        null => "audiobooks.storage.looking",
        CredentialStorage.WindowsDataProtection => "audiobooks.storage.encrypted",
        CredentialStorage.Keyring => "audiobooks.storage.keyring",
        _ => "audiobooks.storage.plain",
    });

    private async Task ReadStorageAsync() => Storage = await _feature.StorageAsync();

    // What was found is only what was found at that address.
    partial void OnAddressChanged(string value)
    {
        Found = null;
        AddressError = null;
        SignInError = null;
    }

    partial void OnMethodChanged(int value) => SignInError = null;

    /// <summary>Finds the server, then signs in: one button, and Enter, for both.</summary>
    [RelayCommand]
    private Task AcceptAsync() => Found is { } found ? SignInAsync(found) : FindAsync();

    private Task FindAsync() => RunAsync("audiobooks.connect.finding", async ct =>
    {
        AddressError = null;
        var address = Address;
        var found = await _feature.Servers.FindAsync(address, ct);
        if (address != Address)
            return;
        if (_again is not null && (found.Kind != _again.Kind || found.Address != _again.Address))
            throw new AudiobookException(AudiobookProblem.NotAServer);
        Found = found;
        Method = 0;
    }, text => AddressError = text);

    private async Task SignInAsync(FoundServer found)
    {
        SignInError = null;
        var withPassword = ShowsPassword;
        if (withPassword && (Username.Trim().Length == 0 || Password.Length == 0))
        {
            SignInError = Strings.Get("audiobooks.connect.missingPassword");
            FocusMoved?.Invoke();
            return;
        }
        if (!withPassword && ApiKey.Trim().Length == 0)
        {
            SignInError = Strings.Get("audiobooks.connect.missingKey");
            FocusMoved?.Invoke();
            return;
        }
        var connected = false;
        await RunAsync("audiobooks.connect.signingIn", async ct =>
        {
            if (withPassword)
            {
                var password = Password;
                Password = "";
                await _feature.Servers.ConnectWithPasswordAsync(found, Username.Trim(), password, ct);
            }
            else
            {
                await _feature.Servers.ConnectWithKeyAsync(found, ApiKey.Trim(), ct);
                ApiKey = "";
            }
            connected = true;
        }, text => SignInError = text);
        if (connected)
            Succeeded?.Invoke();
    }

    private async Task RunAsync(string busy, Func<CancellationToken, Task> run, Action<string> failed)
    {
        BusyText = Strings.Get(busy);
        IsBusy = true;
        try
        {
            await run(_closed.Token);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
        }
        catch (AudiobookException ex)
        {
            failed(AudiobookText.Describe(ex, name: null));
        }
        catch (Exception ex)
        {
            AppLog.Write("audiobooks", $"connecting failed: {ex.GetType().Name}: {ex.Message}");
            failed(Strings.Format("audiobooks.error.badAnswer", ("server", Strings.Get("audiobooks.error.theServer"))));
        }
        finally
        {
            IsBusy = false;
        }
        if (!_closed.IsCancellationRequested)
            FocusMoved?.Invoke();
    }

    /// <summary>The dialog closed: nothing it asked for goes on.</summary>
    public void Cancel()
    {
        _closed.Cancel();
        Password = "";
        ApiKey = "";
    }
}
