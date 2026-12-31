// SPDX-License-Identifier: GPL-3.0-only
using System.IO;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using CurveAlign.App.Presentation;
using CurveAlign.App.Startup;
using CurveAlign.App.Views;
using CurveAlign.Core;
using CurveAlign.Core.Domain;
using CurveAlign.Core.Configuration;
using Xunit;

namespace CurveAlign.Tests;

public sealed class TrayTests
{
    private const string OldExe = @"D:\Old Portable\AMD-Ryzen-CurveAlign.exe";
    private const string CurrentExe = @"C:\Program Files\CurveTamer\AMD-Ryzen-CurveAlign.exe";
    private const string OwnerSid = "S-1-5-21-111-222-333-1001";

    [Fact]
    public async Task BootConflictRequiresExplicitRemovalAndRecheck()
    {
        var xml = WindowsStartupTaskManager.BuildTaskXml(OldExe);
        var status = WindowsStartupTaskManager.InspectTasks(CurrentExe, xml, xml);
        Assert.Throws<InvalidOperationException>(() => WindowsStartupTaskManager.RequireSafeToggle(status));
        Assert.True(WindowsStartupTaskManager.CanRemove(status.Conflicts));
        var deleted = new List<string>();
        Task<bool> Delete(TaskConflict task)
        {
            deleted.Add(task.Name);
            return Task.FromResult(true);
        }

        var changed = WindowsStartupTaskManager.InspectTasks(CurrentExe, null, xml);
        Assert.False(await WindowsStartupTaskManager.DeleteVerifiedAsync(changed, status.Conflicts, Delete));
        Assert.Empty(deleted);
        Assert.True(await WindowsStartupTaskManager.DeleteVerifiedAsync(status, status.Conflicts, Delete));
        Assert.Equal([WindowsStartupTaskManager.TaskName, WindowsStartupTaskManager.LegacyTask], deleted);
        WindowsStartupTaskManager.RequireSafeToggle(WindowsStartupTaskManager.InspectTasks(CurrentExe, null, null));
        Assert.DoesNotContain("/F", WindowsStartupTaskManager.BuildCreateArguments("task.xml"));
    }

    [Fact]
    public async Task LegacyConflictLeavesWorkingRegistrationAlone()
    {
        var xml = WindowsStartupTaskManager.BuildTaskXml(CurrentExe);
        var status = WindowsStartupTaskManager.InspectTasks(CurrentExe, xml, xml);
        Assert.Throws<InvalidOperationException>(() => WindowsStartupTaskManager.RequireSafeToggle(status));
        Assert.Equal(WindowsStartupTaskManager.LegacyTask, Assert.Single(status.Conflicts).Name);
        Assert.True(await WindowsStartupTaskManager.DeleteVerifiedAsync(status, status.Conflicts,
            task => Task.FromResult(task.Name == WindowsStartupTaskManager.LegacyTask)));
        WindowsStartupTaskManager.RequireSafeToggle(WindowsStartupTaskManager.InspectTasks(CurrentExe, xml, null));
    }

    [Fact]
    public async Task UnrecognizedActionBlocksTheEntireRemoval()
    {
        var boot = WindowsStartupTaskManager.BuildTaskXml(OldExe);
        var tray = CcdTrayTask.BuildXml(OldExe, OwnerSid);
        IEnumerable<string> Invalid(string xml, string argument)
        {
            yield return "<bad";
            yield return xml.Replace(ProductInfo.ExecutableName, "other.exe", StringComparison.Ordinal);
            yield return xml.Replace(argument, argument + " --other", StringComparison.Ordinal);
            yield return xml.Replace("</Actions>", "<Exec/></Actions>", StringComparison.Ordinal);
            yield return xml.Replace("</Exec>", "<Command>other.exe</Command></Exec>", StringComparison.Ordinal);
        }

        var calls = 0;
        foreach (var invalid in Invalid(boot, WindowsStartupTaskManager.ApplyArgument))
        {
            var status = WindowsStartupTaskManager.InspectTasks(CurrentExe, boot, invalid);
            Assert.False(WindowsStartupTaskManager.CanRemove(status.Conflicts));
            Assert.False(await WindowsStartupTaskManager.DeleteVerifiedAsync(status, status.Conflicts,
                _ => Task.FromResult(++calls > 0)));
        }
        foreach (var invalid in Invalid(tray, TrayPolicy.Argument))
            Assert.False(CcdTrayTask.DeleteVerified(invalid, CurrentExe, OwnerSid, "", () => calls++));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void TrayConflictCannotToggleAndOnlyMovedTaskCanBeRemoved()
    {
        var xml = CcdTrayTask.BuildXml(OldExe, OwnerSid);
        var status = CcdTrayTask.ParseXml(xml, CurrentExe, OwnerSid);
        Assert.False(CcdTrayTask.CanToggle(status));
        var calls = 0;
        Assert.False(CcdTrayTask.DeleteVerified(xml, OldExe, OwnerSid, "", () => calls++));
        Assert.True(CcdTrayTask.DeleteVerified(xml, CurrentExe, OwnerSid, "", () => calls++));
        Assert.Equal(1, calls);
        Assert.True(CcdTrayTask.CanToggle(TrayTaskStatus.Missing));
    }

    [Theory]
    [InlineData(true, true, true, false, false, true)]
    [InlineData(false, true, true, false, false, false)]
    [InlineData(true, false, true, false, false, false)]
    [InlineData(true, true, false, false, false, false)]
    [InlineData(true, true, true, true, false, false)]
    [InlineData(true, true, true, false, true, false)]
    public void OnlyActiveMonitoringCanKeepWindowResident(bool enabled, bool rules, bool supported,
        bool screenshot, bool exiting, bool hide)
    {
        var settings = new SchedulerSettings
        {
            Enabled = enabled,
            Rules = rules ? [new("Launcher.exe", ScheduleRole.Launcher)] : []
        };
        Assert.Equal(hide, TrayPolicy.ShouldHide(settings, supported, screenshot, exiting));
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, false, false)]
    public void NormalRunsAlwaysShowAnIconButOnlyMonitoringMayHide(bool supported, bool enabled,
        bool hasRules, bool canHide)
    {
        var settings = new SchedulerSettings
        {
            Enabled = enabled,
            Rules = hasRules ? [new("Game.exe", ScheduleRole.Game)] : []
        };
        Assert.True(TrayPolicy.ShouldShowIcon(screenshot: false, exiting: false));
        Assert.Equal(canHide, TrayPolicy.ShouldHide(settings, supported, false, false));
        Assert.Equal(!canHide, TrayPolicy.ShouldRestore(canHide, true, false, supported, hasRules));
        Assert.True(TrayPolicy.ShouldRestore(canHide, false, false, supported, hasRules));
    }

    [Fact]
    public void ScreenshotsAndExitNeverRegisterAnIcon()
    {
        Assert.False(TrayPolicy.ShouldShowIcon(screenshot: true, exiting: false));
        Assert.False(TrayPolicy.ShouldShowIcon(screenshot: false, exiting: true));
    }

    [Fact]
    public void PausingFromTrayMayKeepAnExistingWindowHiddenOnlyWhileItRemainsReachable()
    {
        Assert.False(TrayPolicy.ShouldRestore(false, true, true, true, true));
        Assert.True(TrayPolicy.ShouldRestore(false, false, true, true, true));
        Assert.True(TrayPolicy.ShouldRestore(false, true, true, false, true));
        Assert.True(TrayPolicy.ShouldRestore(false, true, true, true, false));
    }

    [Fact]
    public void TrayMenuTracksTopology()
    {
        var commands = Enum.GetValues<TrayCommand>();
        Assert.Equal([TrayCommand.Open, TrayCommand.Exit],
            commands.Where(c => SchedulerTrayIcon.IsAvailable(c, false)));
        Assert.Equal([TrayCommand.Open, TrayCommand.Scheduler, TrayCommand.Toggle, TrayCommand.Exit],
            commands.Where(c => SchedulerTrayIcon.IsAvailable(c, true)));
    }

    [Theory]
    [InlineData(UiLanguage.ZhCn, "未启用", "待机", "生效中", "已暂停")]
    [InlineData(UiLanguage.English, "Disabled", "Standby", "Active", "Paused")]
    public void TooltipOmitsSchedulingOnSingleCcd(UiLanguage language, string off, string idle, string active,
        string paused)
    {
        var l = new Localizer(language);
        Assert.Equal(ProductInfo.DisplayName, SchedulerTrayIcon.Tooltip(l, false, true, true, false));
        Assert.EndsWith(off, SchedulerTrayIcon.Tooltip(l, true, false, false, false), StringComparison.Ordinal);
        Assert.EndsWith(idle, SchedulerTrayIcon.Tooltip(l, true, true, false, false), StringComparison.Ordinal);
        Assert.EndsWith(active, SchedulerTrayIcon.Tooltip(l, true, true, true, false), StringComparison.Ordinal);
        Assert.EndsWith(paused, SchedulerTrayIcon.Tooltip(l, true, false, false, true), StringComparison.Ordinal);
    }

    [Fact]
    public void TrayArgumentIsAnExclusiveStartupMode()
    {
        Assert.True(TrayPolicy.IsTray(["--tray"]));
        Assert.True(TrayPolicy.IsTray(["--TRAY"]));
        Assert.False(TrayPolicy.IsTray([]));
        Assert.False(TrayPolicy.IsTray(["--tray", WindowsStartupTaskManager.ApplyArgument]));
        Assert.False(TrayPolicy.IsTray(["--screenshot-suite", "--tray"]));
        Assert.False(TrayPolicy.IsTray(["--tray-other"]));
    }

    private sealed class TaskComError(int code) : COMException("Simulated task lookup", code);

    [Fact]
    public void MissingTaskRecognizesBothClrAndComExceptions()
    {
        Exception[] missing =
        [
            new FileNotFoundException(),
            new DirectoryNotFoundException(),
            new TaskComError(unchecked((int)0x80070002)),
            new TaskComError(unchecked((int)0x80070003))
        ];
        foreach (var error in missing)
            Assert.Equal(TrayTaskStatus.Missing, CcdTrayTask.QueryTask(() => throw error, "test.exe", "sid"));
    }

    [Fact]
    public void TaskReadFailuresAndConflictsAreNotMistakenForAnUnregisteredTask()
    {
        var denied = new TaskComError(unchecked((int)0x80070005));
        Assert.Same(denied, Assert.Throws<TaskComError>(() =>
            CcdTrayTask.QueryTask(() => throw denied, "test.exe", "sid")));
        Assert.Throws<UnauthorizedAccessException>(() =>
            CcdTrayTask.QueryTask(() => throw new UnauthorizedAccessException(), "test.exe", "sid"));
        Assert.Equal(TrayTaskStatus.Conflict, CcdTrayTask.QueryTask(() => "<bad", "test.exe", "sid"));
    }

    [Fact]
    public void SignInTaskIsInteractiveBoundToTheUserAndInstallationAndIndependentFromBootApply()
    {
        const string sid = "S-1-5-21-111-222-333-1001";
        const string exe = @"C:\Apps\笔电 & Games\AMD-Ryzen-CurveAlign.exe";
        Assert.NotEqual(WindowsStartupTaskManager.TaskName, CcdTrayTask.TaskName(sid));
        Assert.NotEqual(CcdTrayTask.TaskName(sid), CcdTrayTask.TaskName(sid + "1"));
        var xml = CcdTrayTask.BuildXml(exe, sid);
        var task = XElement.Parse(xml);
        var n = task.Name.Namespace;
        Assert.Equal("--tray", task.Descendants(n + "Arguments").Single().Value);
        Assert.Equal("InteractiveToken", task.Descendants(n + "LogonType").Single().Value);
        Assert.Equal("HighestAvailable", task.Descendants(n + "RunLevel").Single().Value);
        Assert.Equal(sid, task.Descendants(n + "LogonTrigger").Single().Element(n + "UserId")!.Value);
        Assert.Equal("PT0S", task.Descendants(n + "ExecutionTimeLimit").Single().Value);
        Assert.Empty(task.Descendants(n + "BootTrigger"));
        Assert.Equal(TrayTaskStatus.Enabled, CcdTrayTask.ParseXml(xml, exe, sid));
        Assert.Equal(TrayTaskStatus.Conflict, CcdTrayTask.ParseXml(xml, exe + ".other", sid));
        Assert.Equal(TrayTaskStatus.Conflict, CcdTrayTask.ParseXml(xml, exe, sid + "1"));
        Assert.Equal(TrayTaskStatus.Conflict, CcdTrayTask.ParseXml("<bad", exe, sid));
        foreach (var token in new[] { "--tray", "InteractiveToken", "HighestAvailable", "PT45S", "PT0S" })
            Assert.Equal(TrayTaskStatus.Conflict, CcdTrayTask.ParseXml(
                xml.Replace(token, "other", StringComparison.Ordinal), exe, sid));
        const string account = @"Machine\LocalUser";
        var normalized = xml.Replace(sid, account, StringComparison.Ordinal);
        Assert.Equal(TrayTaskStatus.Enabled, CcdTrayTask.ParseXml(normalized, exe, sid, account));
        Assert.Equal(TrayTaskStatus.Conflict, CcdTrayTask.ParseXml(normalized, exe, sid));
        task.Element(n + "Settings")!.SetElementValue(n + "Enabled", false);
        Assert.Equal(TrayTaskStatus.Disabled, CcdTrayTask.ParseXml(task.ToString(), exe, sid));
        task.Element(n + "Actions")!.Add(new XElement(n + "Exec"));
        Assert.Equal(TrayTaskStatus.Conflict, CcdTrayTask.ParseXml(task.ToString(), exe, sid));
    }
}
