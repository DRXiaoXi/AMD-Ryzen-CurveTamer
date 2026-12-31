// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using CurveAlign.App.Presentation;
using CurveAlign.App.Startup;
using CurveAlign.Core;

namespace CurveAlign.App.Views;

public partial class UpdateWindow : Window
{
    private readonly MainViewModel _host;
    private readonly ReleaseInfo _release;
    private bool _saving;

    internal UpdateWindow(Window owner, MainViewModel host, ReleaseInfo release)
    {
        InitializeComponent();
        Owner = owner;
        _host = host;
        _release = release;
        DataContext = host.L;
        Versions.Text = $"v{ProductInfo.Version}  →  {release.Tag}";
        Notes.Text = release.Summary.Length == 0 ? host.L["update_no_notes"] : release.Summary;
        Mirror.Content = host.L.Format("update_mirror", GitHubUpdateService.Code);
        Closing += (_, e) => e.Cancel = _saving;
    }

    internal static void OpenPage(Window owner, Localizer text, string page)
    {
        var mirror = page == GitHubUpdateService.Quark;
        var url = mirror ? GitHubUpdateService.Quark : GitHubUpdateService.ReleasePage(page);
        if (mirror)
        {
            try { Clipboard.SetText(GitHubUpdateService.Code); }
            catch (System.Runtime.InteropServices.ExternalException) { }
        }
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(owner, text["update_open_failed"], ProductInfo.DisplayName);
        }
    }

    private void GitHub_Click(object sender, RoutedEventArgs e) => OpenPage(this, _host.L, _release.Page);
    private void Mirror_Click(object sender, RoutedEventArgs e) => OpenPage(this, _host.L, GitHubUpdateService.Quark);

    private async void Skip_Click(object sender, RoutedEventArgs e)
    {
        if (_saving)
            return;
        _saving = true;
        IsEnabled = false;
        try { await _host.SkipUpdateAsync(_release.Tag); }
        catch (Exception)
        {
            MessageBox.Show(this, _host.L["update_skip_failed"], ProductInfo.DisplayName);
            return;
        }
        finally { _saving = false; IsEnabled = true; }
        Close();
    }
}
