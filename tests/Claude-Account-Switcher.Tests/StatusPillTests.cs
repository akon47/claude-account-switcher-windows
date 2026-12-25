using System.IO;
using ClaudeAccountSwitcher.Models;
using ClaudeAccountSwitcher.Services;
using ClaudeAccountSwitcher.Services.Terminal;
using ClaudeAccountSwitcher.ViewModels;
using Xunit;

namespace ClaudeAccountSwitcher.Tests;

/// <summary>
/// 대화 창을 닫아 둔 동안 떠 있는 작은 창의 내용: 탭들의 상태에서 "지금 가장 알아야 할 것"을 고르는 규칙.
/// 화면 없이 모델만 본다 — 탭은 만들기만 하고 프로그램은 띄우지 않는다.
/// </summary>
[Collection("AppPaths")]
public class StatusPillTests : IDisposable
{
    private readonly FakeHome _home = new();
    private readonly TerminalService _terminals = new();
    private readonly StatusPillViewModel _pill;

    public StatusPillTests() => _pill = new StatusPillViewModel(_terminals);

    public void Dispose()
    {
        _terminals.Dispose();
        _home.Dispose();
    }

    private TerminalSession Add(string name = "계정", string folder = "repo")
    {
        TerminalSession session = new(new Profile { Name = name }, new ShellCommand("cmd.exe", "", Path.Combine(Path.GetTempPath(), folder), null), TerminalKind.Chat);
        _terminals.Sessions.Add(session);
        return session;
    }

    private static ProgramStatus Blocked(string kind) => new(ProgramState.Blocked, kind, null);

    [Fact]
    public void A_row_per_tab_follows_tabs_being_opened_and_closed()
    {
        var a = Add("a");
        var b = Add("b");
        Assert.Equal([a, b], _pill.Rows.Select(r => r.Session));

        _terminals.Sessions.Remove(a);
        Assert.Equal([b], _pill.Rows.Select(r => r.Session));
    }

    [Fact]
    public void Waiting_comes_before_finished_and_finished_before_working()
    {
        var working = Add("a");
        var done = Add("b");
        var waiting = Add("c");
        Add("d");

        working.IsBusy = true;
        Assert.Equal(PillState.Working, _pill.State);
        Assert.Null(_pill.Target); // 일하는 중일 뿐이면 볼 일이 있는 탭은 없다 — 누르면 대화 창이 그대로 열린다

        done.HasUnread = true;
        Assert.Equal(PillState.Done, _pill.State);
        Assert.Same(done, _pill.Target);

        waiting.Program = Blocked(ProgramStatus.Permission);
        Assert.Equal(PillState.Waiting, _pill.State);
        Assert.Same(waiting, _pill.Target);
        Assert.Equal([PillState.Working, PillState.Done, PillState.Waiting, PillState.Idle], _pill.Rows.Select(r => r.State));
    }

    [Fact]
    public void Clicking_opens_the_tab_that_needs_you_or_just_the_window()
    {
        var a = Add();
        TerminalSession? openedTab = null;
        int openedWindow = 0;
        _pill.OpenTabRequested += s => openedTab = s;
        _pill.OpenRequested += () => openedWindow++;

        _pill.OpenCommand.Execute(null);
        Assert.Equal(1, openedWindow);
        Assert.Null(openedTab);

        a.Program = Blocked(ProgramStatus.Question);
        _pill.OpenCommand.Execute(null);
        Assert.Same(a, openedTab);
        Assert.Equal(1, openedWindow);
    }

    [Fact]
    public void The_line_names_the_tab_only_when_one_tab_is_in_that_state()
    {
        var a = Add("회사", "shop-web");
        var b = Add("개인", "notes");

        a.IsBusy = true;
        Assert.Equal("회사 · shop-web", _pill.Detail);

        b.IsBusy = true;
        Assert.Null(_pill.Detail); // 둘이 일하면 어느 탭인지 대신 몇 개인지 말한다
    }

    [Fact]
    public void Elapsed_time_shows_after_a_minute_of_work()
    {
        var a = Add();
        a.IsBusy = true;
        Assert.Null(_pill.Elapsed);

        a.WorkingSince = DateTime.Now.AddMinutes(-3);
        _pill.Refresh();
        Assert.NotNull(_pill.Elapsed);

        a.IsBusy = false;
        Assert.Null(_pill.Elapsed);
        Assert.Null(a.WorkingSince);
    }

    [Fact]
    public void Only_the_first_dots_are_shown_and_the_rest_are_counted()
    {
        for (int i = 0; i < 7; i++) Add();
        Assert.Equal(5, _pill.Dots.Count);
        Assert.Equal("+2", _pill.Overflow);
    }

    [Fact]
    public void An_ended_tab_never_outranks_a_live_one()
    {
        var ended = Add("a");
        Add("b");
        ended.IsExited = true;
        Assert.Equal(PillState.Idle, _pill.State);
    }

    private static SessionUsage Usage(double session, double weekly = 60) =>
        new(new UsageWindow(session, DateTimeOffset.Now.AddMinutes(80)), new UsageWindow(weekly, DateTimeOffset.Now.AddDays(3)), []);

    [Fact]
    public void A_tab_stopped_by_its_limit_says_so_instead_of_finished()
    {
        var a = Add("a");
        a.HasUnread = true; // 한도를 다 써서 멈춘 일은 claude 에게는 그냥 끝난 일이다
        a.Profile.LastUsage = Usage(0);
        _pill.Refresh();

        Assert.Equal(PillState.Limited, _pill.State);
        Assert.Equal(PillState.Limited, Assert.Single(_pill.Rows).State);
        Assert.NotNull(_pill.Elapsed); // 언제 다시 차는지
        Assert.Same(a, _pill.Target);  // 누르면 그 탭 — 거기서 다른 계정으로 이어할 수 있다

        a.Profile.LastUsage = Usage(100); // 다시 찼다
        _pill.Refresh();
        Assert.Equal(PillState.Done, _pill.State);
    }

    [Fact]
    public void A_spent_limit_ranks_below_work_and_answers_but_above_idle()
    {
        var limited = Add("a");
        limited.Profile.LastUsage = Usage(60, 0); // 주간을 다 썼다
        Add("b");
        _pill.Refresh();
        Assert.Equal(PillState.Limited, _pill.State);

        var working = Add("c");
        working.IsBusy = true;
        Assert.Equal(PillState.Working, _pill.State);
        Assert.Null(_pill.Target);

        var done = Add("d");
        done.HasUnread = true;
        Assert.Same(done, _pill.Target);
    }

    [Fact]
    public void Working_on_an_almost_spent_account_is_pointed_out()
    {
        var a = Add("a");
        a.IsBusy = true;
        Assert.Null(_pill.LimitNote);

        a.Profile.LastUsage = Usage(7);
        _pill.Refresh();
        Assert.Equal(PillState.Working, _pill.State);
        Assert.Contains("7", _pill.LimitNote);
        Assert.Contains("7", _pill.Rows[0].LimitNote);

        a.Profile.LastUsage = Usage(40);
        _pill.Refresh();
        Assert.Null(_pill.LimitNote);
    }

    [Fact]
    public void An_api_key_account_has_no_limit_to_report()
    {
        TerminalSession session = new(new Profile { Name = "k", Kind = AccountKind.ApiKey, LastUsage = Usage(0) },
            new ShellCommand("cmd.exe", "", Path.GetTempPath(), null), TerminalKind.Chat);
        _terminals.Sessions.Add(session);

        Assert.Equal(PillState.Idle, _pill.State);
    }
}
