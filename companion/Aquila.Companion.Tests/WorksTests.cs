using AquilaLocal.Companion;
using AquilaLocal.Companion.Living;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class WorksTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);

    private static WorkSession Session(string heading, string text, string revises = "", string title = "Salt Hours") =>
        new(title, "poems", heading, text, revises, "I wrote it on the bus.", false, "");

    [Fact]
    public void A_session_reads_the_piece_and_says_when_nothing_is_made()
    {
        WorkSession? s = Works.Parse("{\"makes\":true,\"work_title\":\"Salt Hours\",\"kind\":\"Poems\",\"heading\":\"Tide\",\"text\":\"The tide came in like a rumour, all teeth and lace.\",\"revises\":\"\",\"note\":\"First draft.\",\"share\":true,\"share_why\":\"it's about them\"}");
        Assert.Equal("poems", s!.Kind);
        Assert.True(s.Share);
        Assert.Null(Works.Parse("{\"makes\":false,\"text\":\"\"}"));
        Assert.Null(Works.Parse("{\"makes\":true,\"text\":\"short\"}"));
        Assert.Null(Works.Parse("nope"));
    }

    [Fact]
    public void Pieces_build_up_and_a_revision_takes_the_old_ones_place()
    {
        var work = new Work { PursuitId = "p1" };
        Works.Add(work, Session("Tide", "The tide came in like a rumour."), Now);
        Works.Add(work, Session("Gulls", "Gulls argue over nothing, as we do."), Now.AddDays(1));
        WorkPiece revised = Works.Add(work, Session("Tide (again)", "The tide came in like a rumour, all teeth and lace.", revises: "Tide"), Now.AddDays(2));
        Assert.Equal("Salt Hours", work.Title);
        Assert.Equal(new[] { "Tide (again)", "Gulls" }, work.Current.Select(p => p.Heading));
        Assert.Equal(3, work.Pieces.Count);
        Assert.NotEmpty(revised.Revises);
        string md = work.Render();
        Assert.StartsWith("# Salt Hours", md);
        Assert.Contains("all teeth and lace", md);
        Assert.DoesNotContain("like a rumour.\n", md);
    }

    [Fact]
    public void The_writer_sees_what_she_made_and_the_chat_line_carries_the_newest_piece()
    {
        var work = new Work { PursuitId = "p1" };
        Works.Add(work, Session("Tide", "The tide came in like a rumour."), Now);
        var pursuit = new Pursuit { Title = "A chapbook", Progress = 3, Want = "to be read" };
        string user = Works.User("sheet", pursuit, work, "I sat by the harbour.", "");
        Assert.Contains("like a rumour", user);
        Assert.Contains("first piece", Works.User("sheet", pursuit, null, "scene", ""));
        string line = Works.ChatLine(new[] { work }, Now.AddHours(5));
        Assert.Contains("Salt Hours", line);
        Assert.Contains("like a rumour", line);
        Assert.DoesNotContain("like a rumour", Works.ChatLine(new[] { work }, Now.AddDays(5)));
        Assert.Equal("", Works.ChatLine(new List<Work>(), Now));
        Assert.Contains("The tide came in", Works.ShareCue(work, work.Pieces[0], "", Now));
    }

    [Fact]
    public void The_prompt_names_no_fixed_kind_of_work_for_anyone()
    {
        string p = Works.Prompt("Tanya", Outcomes.Fine);
        Assert.DoesNotContain("Tanya's poetry", p);
        Assert.Contains("never a description", p);
    }

    [Fact]
    public void The_store_round_trips_and_refuses_odd_ids()
    {
        string root = Path.Combine(Path.GetTempPath(), "works-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WorkStore(root);
            var work = new Work { PursuitId = "ab12cd34" };
            Works.Add(work, Session("Tide", "The tide came in like a rumour."), Now);
            store.Save("tanya", work);
            Assert.Equal("Salt Hours", store.Load("tanya", "ab12cd34")!.Title);
            Assert.Single(store.All("tanya"));
            Assert.Null(store.Load("tanya", "ffff0000"));
            Assert.Throws<PersonaConfigException>(() => store.Load("tanya", "../x"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }
}
