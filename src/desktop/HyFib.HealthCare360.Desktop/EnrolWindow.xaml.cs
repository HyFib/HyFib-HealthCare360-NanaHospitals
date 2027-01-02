using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using HyFib.HealthCare360.Desktop.Services;
using Serilog;

namespace HyFib.HealthCare360.Desktop;

/// <summary>
/// Enrols this computer after setup (SRS DED-05), for a Windows account that pressed "Skip for now" at its first start, or
/// whose enrolment was revoked. It is setup's last step alone, over the connection the main window already pins, and asks for
/// the same one-time code. The code is typed here, in a window of HC360 Desktop's own, and never passes through the staff app.
/// </summary>
public partial class EnrolWindow : Window
{
    private readonly DesktopSettings _settings;
    private readonly ServerClient _client;
    private bool _busy;

    internal EnrolWindow(DesktopSettings settings, ServerClient client)
    {
        InitializeComponent();
        _settings = settings;
        _client = client;
        AccountText.Text =
            $"This enrols HC360 Desktop for the Windows account {Environment.UserName} only. Every other account on this computer that needs it is enrolled with a code of its own.";
        DeviceName.Text = settings.DeviceName ?? DeviceEnrolment.SuggestedName(Environment.MachineName, Environment.UserName);
        Loaded += (_, _) => EnrolmentCode.Focus();
    }

    private async void OnEnrolClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        var code = EnrolmentCode.Text.Trim();
        var name = DeviceName.Text.Trim();
        if (DeviceEnrolment.Problem(code, name) is { } problem)
        {
            ShowError(problem);
            return;
        }

        SetBusy(true);
        try
        {
            // No check of the CA fingerprint in the answer, as setup makes: the connection is already pinned to the hospital CA.
            var result = await _client.EnrollAsync(code, name, CancellationToken.None);
            _settings.Enrol(result.DeviceId, result.DeviceSecret, name, _settings.Save);
            Log.Information("Enrolled this computer as device {DeviceId}", result.DeviceId);
            SetBusy(false);
            if (IsVisible)
            {
                DialogResult = true;
            }
        }
        catch (ServerProblemException ex)
        {
            ShowError(ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log.Information(ex, "The server could not be reached to enrol this computer");
            ShowError("The server could not be reached. Check the network connection and try again.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The server has used the code and lists the device, but this computer could not keep its secret.
            Log.Error(ex, "The enrolment could not be saved");
            ShowError(
                $"The enrolment could not be saved on this computer, and its code is used up. Ask an administrator to revoke '{name}' in Administration › Devices and make a new code.");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        EnrolButton.IsEnabled = !busy;
        CancelButton.IsEnabled = !busy;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    /// <summary>Not while the server is asked: it may use the code, and this computer must then keep what it gives.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = _busy;
        base.OnClosing(e);
    }
}
