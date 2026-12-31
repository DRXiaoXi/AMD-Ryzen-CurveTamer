// SPDX-License-Identifier: GPL-3.0-only
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml;
using System.Xml.Linq;
using CurveAlign.Core.Configuration;

namespace CurveAlign.App.Startup;

internal enum TrayTaskStatus { Missing, Enabled, Disabled, Conflict, Error }

internal static class TrayPolicy
{
    internal const string Argument = "--tray";
    internal static bool IsTray(IReadOnlyList<string> args) => args.Count == 1 &&
        string.Equals(args[0], Argument, StringComparison.OrdinalIgnoreCase);

    internal static bool ShouldShowIcon(bool screenshot, bool exiting) => !screenshot && !exiting;

    internal static bool ShouldHide(SchedulerSettings settings, bool supported, bool screenshot, bool exiting) =>
        ShouldShowIcon(screenshot, exiting) && supported && settings.Enabled && settings.Rules.Count != 0;

    // A pause from the tray may keep an already hidden window there, but never
    // authorizes a new close-to-tray or a hidden sign-in launch.
    internal static bool ShouldRestore(bool canHide, bool iconAvailable, bool pausedFromTray,
        bool supported, bool hasRules) =>
        !iconAvailable || (!canHide && !(pausedFromTray && supported && hasRules));
}

internal interface ITrayTask
{
    string Name { get; }
    Task<TrayTaskStatus> DeleteConflictingAsync();
    Task<TrayTaskStatus> QueryAsync();
    Task<TrayTaskStatus> SetEnabledAsync(bool enable);
}

internal sealed class CcdTrayTask : ITrayTask
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    internal static string TaskName(string sid) => $"CurveTamer {sid} CcdTray";

    internal static string BuildXml(string executable, string sid)
    {
        var n = Ns;
        var task = new XElement(n + "Task", new XAttribute("version", "1.4"),
            new XElement(n + "RegistrationInfo", new XElement(n + "Description", "CurveTamer · CCD tray")),
            new XElement(n + "Triggers", new XElement(n + "LogonTrigger",
                new XElement(n + "Enabled", true), new XElement(n + "UserId", sid),
                // Leave the existing 30-second boot task time to finish first.
                new XElement(n + "Delay", "PT45S"))),
            new XElement(n + "Principals", new XElement(n + "Principal", new XAttribute("id", "Owner"),
                new XElement(n + "UserId", sid), new XElement(n + "LogonType", "InteractiveToken"),
                new XElement(n + "RunLevel", "HighestAvailable"))),
            new XElement(n + "Settings",
                new XElement(n + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(n + "DisallowStartIfOnBatteries", false),
                new XElement(n + "StopIfGoingOnBatteries", false),
                new XElement(n + "StartWhenAvailable", true),
                new XElement(n + "Enabled", true),
                new XElement(n + "Hidden", false),
                new XElement(n + "ExecutionTimeLimit", "PT0S")),
            new XElement(n + "Actions", new XAttribute("Context", "Owner"), new XElement(n + "Exec",
                new XElement(n + "Command", Path.GetFullPath(executable)),
                new XElement(n + "Arguments", TrayPolicy.Argument),
                new XElement(n + "WorkingDirectory", Path.GetDirectoryName(Path.GetFullPath(executable))))));
        return task.ToString(SaveOptions.DisableFormatting);
    }

    internal static TrayTaskStatus ParseXml(string xml, string executable, string sid, string? account = null)
    {
        try
        {
            var n = Ns;
            var root = XElement.Parse(xml);
            XElement Only(string group, string child)
            {
                var element = root.Elements(n + group).Single().Elements().Single();
                return element.Name == n + child ? element : throw new InvalidDataException();
            }
            var action = Only("Actions", "Exec");
            var trigger = Only("Triggers", "LogonTrigger");
            var principal = Only("Principals", "Principal");
            var settings = root.Elements(n + "Settings").Single();
            var fullPath = Path.GetFullPath(executable);
            bool CurrentUser(XElement element)
            {
                var user = (string?)element.Element(n + "UserId");
                return user == sid || (!string.IsNullOrWhiteSpace(account) &&
                    string.Equals(user, account, StringComparison.OrdinalIgnoreCase));
            }
            if (root.Name != n + "Task" || !CurrentUser(principal) || !CurrentUser(trigger) ||
                principal.Attribute("id") is not { } id || id.Value != (string?)action.Parent?.Attribute("Context") ||
                trigger.Element(n + "Repetition") != null || trigger.Element(n + "EndBoundary") != null ||
                (bool?)settings.Element(n + "Hidden") == true ||
                (string?)principal.Element(n + "LogonType") != "InteractiveToken" ||
                (string?)principal.Element(n + "RunLevel") != "HighestAvailable" ||
                !string.Equals((string?)action.Element(n + "Command"), fullPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals((string?)action.Element(n + "WorkingDirectory"), Path.GetDirectoryName(fullPath),
                    StringComparison.OrdinalIgnoreCase) ||
                (string?)action.Element(n + "Arguments") != TrayPolicy.Argument ||
                (bool?)trigger.Element(n + "Enabled") == false ||
                (bool?)settings.Element(n + "DisallowStartIfOnBatteries") != false ||
                (bool?)settings.Element(n + "StopIfGoingOnBatteries") != false ||
                (TimeSpan?)settings.Element(n + "ExecutionTimeLimit") != TimeSpan.Zero ||
                (TimeSpan?)trigger.Element(n + "Delay") != TimeSpan.FromSeconds(45))
                return TrayTaskStatus.Conflict;
            return (bool?)settings.Element(n + "Enabled") == false ? TrayTaskStatus.Disabled : TrayTaskStatus.Enabled;
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or InvalidDataException
            or FormatException or OverflowException or ArgumentException)
        {
            return TrayTaskStatus.Conflict;
        }
    }

    public string Name
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return TaskName(identity.User?.Value ?? throw new InvalidOperationException());
        }
    }

    public Task<TrayTaskStatus> DeleteConflictingAsync() => Task.Run(() => Access(null, removeConflict: true));

    internal static bool DeleteVerified(string xml, string executable, string sid, string account, Action delete)
    {
        if (ParseXml(xml, executable, sid, account) != TrayTaskStatus.Conflict ||
            !WindowsStartupTaskManager.OwnsAction(xml, TrayPolicy.Argument))
            return false;
        delete();
        return true;
    }

    public Task<TrayTaskStatus> QueryAsync() => Task.Run(() => Access(null));
    public Task<TrayTaskStatus> SetEnabledAsync(bool enable) => Task.Run(() => Access(enable));

    internal static TrayTaskStatus QueryTask(Func<string> readXml, string executable, string sid, string? account = null)
    {
        string xml;
        try { xml = readXml(); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException ||
            ex is COMException && ex.HResult is unchecked((int)0x80070002) or unchecked((int)0x80070003))
        {
            return TrayTaskStatus.Missing;
        }
        return ParseXml(xml, executable, sid, account);
    }

    internal static bool CanToggle(TrayTaskStatus status) =>
        status is TrayTaskStatus.Missing or TrayTaskStatus.Disabled or TrayTaskStatus.Enabled;

    private static TrayTaskStatus Access(bool? enable, bool removeConflict = false)
    {
        // The app is already elevated. Do not store credentials, use SYSTEM or change UAC settings.
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new InvalidOperationException();
        var executable = WindowsStartupTaskManager.ExecutablePath(AppContext.BaseDirectory);
        var name = TaskName(sid);
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        dynamic folder = service.GetFolder(@"\");
        TrayTaskStatus Query() => QueryTask(() => (string)folder.GetTask(name).Xml, executable, sid, identity.Name);

        var current = Query();
        if (removeConflict && current == TrayTaskStatus.Conflict)
        {
            var xml = (string)folder.GetTask(name).Xml;
            return DeleteVerified(xml, executable, sid, identity.Name, () => folder.DeleteTask(name, 0))
                ? Query() : TrayTaskStatus.Conflict;
        }
        if (enable == null || !CanToggle(current))
            return current;
        if (enable.Value)
        {
            if (!File.Exists(executable) || !string.Equals(Environment.ProcessPath, executable,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException();
            if (current == TrayTaskStatus.Missing)
            {
                const int createOnly = 2, interactiveToken = 3;
                folder.RegisterTask(name, BuildXml(executable, sid), createOnly, sid, null, interactiveToken, null);
            }
            else if (current == TrayTaskStatus.Disabled)
                folder.GetTask(name).Enabled = true;
        }
        else if (current is TrayTaskStatus.Enabled or TrayTaskStatus.Disabled)
            folder.DeleteTask(name, 0);
        return Query();
    }
}
