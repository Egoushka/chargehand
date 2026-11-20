using System.Text;
using Chargehand.Modules.Journal.Api;

namespace Chargehand.Modules.Journal.Tests;

/// <summary>The parts of the action log's contract (Api/ActionLog.design.md) that the events/v1 schema and the callers' tests leave open.</summary>
public sealed class ActionLogContractTests : IDisposable
{
    private static readonly DateTimeOffset Kyiv = new DateTimeOffset(2026, 11, 8, 14, 30, 5, 123, TimeSpan.FromHours(2)).AddTicks(9999);

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("chargehand-actionlog-");

    public void Dispose() => _dir.Delete(recursive: true);

    [Fact]
    public void A_session_event_is_one_line_in_a_fixed_field_order_with_its_time_in_utc_milliseconds()
    {
        var e = new ActionEvent("toolu_1", "chargehand/session", "chargehand.tool.called", "Read", Kyiv, "run-1", "Read src/Foo.cs", "read", "ab12");

        Assert.Equal(
            """{"specversion":"1.0","id":"toolu_1","source":"chargehand/session","type":"chargehand.tool.called","subject":"Read","time":"2026-11-08T12:30:05.123Z","datacontenttype":"application/json","data":{"summary":"Read src/Foo.cs","input_sha256":"ab12"},"correlationid":"run-1","actor":{"kind":"agent","id":"chargehand/session","run":"run-1"},"effect":"read","scope":"run:run-1"}""",
            ActionLog.Line(e));
    }

    [Fact]
    public void A_handover_event_is_written_by_a_service_and_has_no_input_hash()
    {
        var e = new ActionEvent("handover:r:pushed", "chargehand/handover", "chargehand.handover.pushed", "pushed", Kyiv, "r", "pushed chargehand/r", "external");

        Assert.Equal(
            """{"specversion":"1.0","id":"handover:r:pushed","source":"chargehand/handover","type":"chargehand.handover.pushed","subject":"pushed","time":"2026-11-08T12:30:05.123Z","datacontenttype":"application/json","data":{"summary":"pushed chargehand/r"},"correlationid":"r","actor":{"kind":"service","id":"chargehand/handover","run":"r"},"effect":"external","scope":"run:r"}""",
            ActionLog.Line(e));
    }

    [Fact]
    public void Line_needs_an_event() => Assert.Throws<ArgumentNullException>(() => ActionLog.Line(null!));

    [Fact]
    public void Append_creates_the_log_and_adds_one_lf_terminated_utf8_line_per_event_without_a_bom()
    {
        var a = new ActionEvent("1", "chargehand/session", "chargehand.tool.called", "Read", Kyiv, "r", "Read a", "read", "h");
        var b = new ActionEvent("2", "chargehand/handover", "chargehand.handover.pushed", "pushed", Kyiv, "r", "pushed", "external");

        ActionLog.Append(_dir.FullName, a);
        ActionLog.Append(_dir.FullName, b);

        var bytes = File.ReadAllBytes(Path.Combine(_dir.FullName, "actions.jsonl"));
        Assert.Equal(Encoding.UTF8.GetBytes(ActionLog.Line(a) + "\n" + ActionLog.Line(b) + "\n"), bytes);
    }

    [Fact]
    public void Append_does_not_create_the_directory() =>
        Assert.Throws<DirectoryNotFoundException>(() => ActionLog.Append(Path.Combine(_dir.FullName, "missing"),
            new ActionEvent("1", "chargehand/session", "chargehand.tool.called", "Read", Kyiv, "r", "Read a", "read")));

    [Fact]
    public void The_names_are_fixed() => Assert.Equal(("actions.jsonl", "events/v1"), (ActionLog.FileName, ActionLog.Contract));

    [Fact]
    public void Replay_skips_blank_lines_without_numbering_them_and_marks_any_line_that_is_not_an_event()
    {
        string[] lines =
        [
            "   ",
            "[1]",
            """{"type":5}""",
            "\t",
            """{"type":"a.b.c","time":1,"subject":"s","data":{"summary":7}}""",
            """{"type":"a.b.c","time":"t","data":"x"}""",
            """{"type":"a.b.c","time":"t","subject":"s","data":{"summary":"done"}}""",
            "{",
        ];

        Assert.Equal(
            ["1 (not an event)", "2 (not an event)", "3 - a.b.c s: ", "4 t a.b.c -: ", "5 t a.b.c s: done", "6 (not an event)"],
            ActionLog.Replay(lines).ToList());
    }

    [Fact]
    public void Replay_needs_lines() => Assert.Throws<ArgumentNullException>(() => ActionLog.Replay(null!).ToList());

    [Fact]
    public void The_replay_command_prints_usage_or_the_missing_path_to_the_error_writer_and_exits_2()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(2, ReplayCli.Run(["a", "b"], output, error));
        Assert.Equal(2, ReplayCli.Run(["/nonexistent/actions.jsonl"], output, error));

        Assert.Equal("", output.ToString());
        Assert.Equal(
            ["usage: chargehand runs replay <actions.jsonl>", "/nonexistent/actions.jsonl: no such file"],
            error.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')));
        Assert.Equal("usage: chargehand runs replay <actions.jsonl>", ReplayCli.Usage);
    }

    [Fact]
    public void The_replay_command_prints_nothing_for_an_empty_log_and_exits_0()
    {
        var file = Path.Combine(_dir.FullName, "actions.jsonl");
        File.WriteAllText(file, "");
        var output = new StringWriter();

        Assert.Equal(0, ReplayCli.Run([file], output, TextWriter.Null));
        Assert.Equal("", output.ToString());
    }

    [Fact]
    public void The_replay_command_needs_its_writers()
    {
        Assert.Throws<ArgumentNullException>(() => ReplayCli.Run(null!, TextWriter.Null, TextWriter.Null));
        Assert.Throws<ArgumentNullException>(() => ReplayCli.Run([], null!, TextWriter.Null));
        Assert.Throws<ArgumentNullException>(() => ReplayCli.Run([], TextWriter.Null, null!));
    }
}
