using Bunit;
using Microsoft.AspNetCore.Components.Web;
using panialera.Components.Pages;
using panialera.Components.Shared;
using panialera.Models;

namespace panialera.Tests.UI;

// The sticky note of pending items. The focus jumps (F2, Escape, bright / dim) live in
// wwwroot/todo-note.js and CSS, and are checked in a browser; here, what the note does with the data.
public class TodoNoteTests : PageTest
{
    private async Task<TodoItem> Item(string title, Priority priority = Priority.Medium, int? customer = null)
    {
        var t = new TodoItem { Title = title, Priority = priority, CustomerId = customer };
        await T.Todos.AddAsync(t);
        await Task.Delay(2); // different CreatedAt
        return t;
    }

    private IRenderedComponent<TodoNote> OpenNote()
    {
        var cut = Render<TodoNote>();
        cut.Find(".todo-note-toggle").Click();
        cut.WaitForElement(".todo-note-input");
        return cut;
    }

    private static List<string> Titles(IRenderedComponent<TodoNote> cut) =>
        cut.FindAll(".todo-note-title").Select(e => e.TextContent.Trim()).ToList();

    [Fact]
    public async Task Folded_it_shows_how_many_are_left()
    {
        await Item("Uno");
        await Item("Dos");
        var done = await Item("Hecho");
        await T.Todos.SetCompletedAsync(done.Id, true);

        var cut = Render<TodoNote>();

        cut.WaitForAssertion(() => Assert.Equal("2", cut.Find(".todo-note-count").TextContent.Trim()));
        Assert.Empty(cut.FindAll(".todo-note-input"));
        Assert.Contains("collapsed", cut.Find(".todo-note").ClassName);
    }

    [Fact]
    public async Task Open_it_lists_the_pending_ones_highest_priority_first()
    {
        await Item("Baja", Priority.Low);
        await Item("Alta", Priority.High);
        await Item("Media vieja");
        await Item("Media nueva");

        var cut = OpenNote();

        cut.WaitForAssertion(() => Assert.Equal(["Alta", "Media nueva", "Media vieja", "Baja"], Titles(cut)));
    }

    [Fact]
    public async Task Adds_with_title_priority_and_customer()
    {
        var marta = (await T.Customers.AddAsync(new Customer { Name = "Marta", Phone = "2645551234" })).customer!;
        var cut = OpenNote();

        cut.Find(".todo-note-input").Input("Bañera rosa de Stitch");
        cut.Find(".todo-note-priority").Change(Priority.High.ToString());
        cut.Find(".todo-note-add input[placeholder^='Buscar cliente']").Focus();
        cut.Find(".todo-note-add input[placeholder^='Buscar cliente']").Input("mar");
        cut.WaitForElement(".search-results-floating.drop-up .search-result-row").Click();
        await cut.Find(".todo-note-add-btn").ClickAsync(new MouseEventArgs());

        var saved = Assert.Single(await T.Todos.GetAllAsync());
        Assert.Equal(("Bañera rosa de Stitch", Priority.High, marta.Id), (saved.Title, saved.Priority, saved.CustomerId));
        cut.WaitForAssertion(() => Assert.Equal(["Bañera rosa de Stitch"], Titles(cut)));
        Assert.Contains("Marta", cut.Find(".todo-note-meta").TextContent);
        // Ready for the next one.
        Assert.Equal("", cut.Find(".todo-note-input").GetAttribute("value") ?? "");
    }

    [Fact]
    public async Task Enter_adds()
    {
        var cut = OpenNote();

        cut.Find(".todo-note-input").Input("Llamar a Pablo");
        await cut.Find(".todo-note-input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal("Llamar a Pablo", Assert.Single(await T.Todos.GetAllAsync()).Title);
    }

    [Fact]
    public async Task Shift_Enter_does_not_add()
    {
        var cut = OpenNote();

        cut.Find(".todo-note-input").Input("Llamar a Pablo");
        await cut.Find(".todo-note-input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter", ShiftKey = true });

        Assert.Empty(await T.Todos.GetAllAsync());
    }

    [Fact]
    public void The_box_is_multiline_with_two_lines()
    {
        var cut = OpenNote();

        var box = cut.Find(".todo-note-input");
        Assert.Equal("TEXTAREA", box.TagName);
        Assert.Equal("2", box.GetAttribute("rows"));
    }

    [Fact]
    public async Task The_first_line_is_the_title_and_the_rest_the_description()
    {
        var cut = OpenNote();

        cut.Find(".todo-note-input").Input("\n  Pedir pañales  \r\nTalle G\nMarca Huggies\n");
        await cut.Find(".todo-note-add-btn").ClickAsync(new MouseEventArgs());

        var saved = Assert.Single(await T.Todos.GetAllAsync());
        Assert.Equal(("Pedir pañales", "Talle G\nMarca Huggies"), (saved.Title, saved.Description));
    }

    [Theory]
    [InlineData("Uno", "Uno", null)]
    [InlineData("  Uno  \n\n", "Uno", null)]
    [InlineData("Uno\nDos", "Uno", "Dos")]
    [InlineData("   \n  ", "", null)]
    public void SplitText(string text, string title, string? description)
    {
        Assert.Equal((title, description), TodoNote.SplitText(text));
    }

    [Fact]
    public async Task Without_a_title_nothing_is_added()
    {
        var cut = OpenNote();

        cut.Find(".todo-note-input").Input("   ");
        await cut.Find(".todo-note-input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        Assert.Empty(await T.Todos.GetAllAsync());
        Assert.Contains("Escribí el pendiente", cut.Find(".todo-note-error").TextContent);
    }

    [Fact]
    public async Task Marking_done_hides_it_and_can_be_undone()
    {
        var t = await Item("Pedir toallitas");
        var cut = OpenNote();

        await cut.WaitForElement(".todo-note-done").ClickAsync(new MouseEventArgs());

        Assert.True(Assert.Single(await T.Todos.GetAllAsync()).Completed);
        cut.WaitForAssertion(() => Assert.Empty(Titles(cut)));
        Assert.Contains("Pedir toallitas", cut.Find(".todo-note-undo").TextContent);

        await cut.Find(".todo-note-undo button").ClickAsync(new MouseEventArgs());

        Assert.False((await T.Todos.GetAllAsync()).Single(x => x.Id == t.Id).Completed);
        cut.WaitForAssertion(() => Assert.Equal(["Pedir toallitas"], Titles(cut)));
        Assert.Empty(cut.FindAll(".todo-note-undo"));
    }

    [Fact]
    public async Task What_changes_on_the_Pendientes_page_shows_on_the_note()
    {
        var cut = Render<TodoNote>();

        await Item("Desde la página");

        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find(".todo-note-count").TextContent.Trim()));
    }

    [Fact]
    public async Task What_is_added_on_the_note_shows_on_the_Pendientes_page()
    {
        var page = Render<Todos>();
        var note = OpenNote();

        note.Find(".todo-note-input").Input("Desde la nota");
        await note.Find(".todo-note-add-btn").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Contains("Desde la nota", page.Find("tbody").TextContent));
    }

    [Fact]
    public void Folding_gives_the_focus_back_to_the_page_and_remembers_it()
    {
        var cut = OpenNote();

        cut.Find(".todo-note-fold").Click();

        Assert.Empty(cut.FindAll(".todo-note-input"));
        JSInterop.VerifyInvoke("todoNote.returnFocus");
    }

    [Fact]
    public void It_always_starts_folded()
    {
        var cut = Render<TodoNote>();

        Assert.Contains("collapsed", cut.Find(".todo-note").ClassName);
        Assert.Empty(cut.FindAll(".todo-note-input"));
    }

    [Fact]
    public void Open_it_has_edges_to_resize_it()
    {
        var cut = OpenNote();

        Assert.Equal(["l", "r", "b", "bl", "br"], cut.FindAll(".todo-note-resize").Select(e => e.GetAttribute("data-edge")!).ToList());
    }

    [Fact]
    public async Task What_is_typed_stays_when_folding_and_opening()
    {
        var cut = OpenNote();
        cut.Find(".todo-note-input").Input("A medio escribir");

        await cut.Find(".todo-note-fold").ClickAsync(new MouseEventArgs());
        await cut.Find(".todo-note-toggle").ClickAsync(new MouseEventArgs());

        Assert.Equal("A medio escribir", cut.WaitForElement(".todo-note-input").GetAttribute("value"));
        Assert.Empty(await T.Todos.GetAllAsync());
    }

    [Fact]
    public void The_note_does_not_take_part_in_the_unsaved_changes_guard()
    {
        var cut = OpenNote();

        cut.Find(".todo-note-input").Input("Algo");

        Assert.False(Guard.IsDirty);
    }
}
