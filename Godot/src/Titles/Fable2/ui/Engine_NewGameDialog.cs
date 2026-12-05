using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Refii.Save;
using Refii.Text;

namespace Refii.Titles.Fable2;

using Refii.Ui;

/// <summary>The Golden Cock's flow, a host menu box (<see cref="Engine_UiMenuBoxDialog"/>).</summary>
public sealed class Engine_NewGameDialog : Engine_UiMenuBoxDialog
{
    private Task<NewGameSaveScan>? _scanTask;
    private NewGameSaveScan? _scan;
    private Action<NewGameSelection?>? _answer;
    private int _sourcePage;

    public void Open(Action<NewGameSelection?> answer, Func<NewGameSaveScan>? scan = null)
    {
        _answer = answer;
        _scan = null;
        _sourcePage = 0;
        IsOpen = true;
        ShowPage(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_CHECKING"), () => Finish(null));
        AddChoice(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_LEAVE"), () => Finish(null));
        if (scan is null)
        {
            var roots = Engine_NewGameRuntime.SaveRoots();
            scan = () => Engine_NewGameCatalog.Scan(roots);
        }
        _scanTask = Task.Run(scan);
    }

    public void ShowError(string error)
    {
        ShowPage(error, ShowOptions);
        AddChoice(Engine_OwnWords.Say("REFII_BACK"), ShowOptions);
    }

    public void ShowWorking()
    {
        ShowPage(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_STARTING"), null);
        AddChoice(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_PLEASE_WAIT"), () => { }, false);
    }

    public void ShowTransitionFailure(string message)
    {
        ShowPage(message, () => Finish(null));
        AddChoice(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_CLOSE"), () => Finish(null));
    }

    public void Dismiss()
    {
        ClearPages();
        _answer = null;
        _scanTask = null;
    }

    /// <summary>The save scan's page, once it has finished.</summary>
    protected override bool Poll()
    {
        if (_scanTask is not { IsCompleted: true } completed)
        {
            return false;
        }

        _scanTask = null;
        _scan = completed.IsCompletedSuccessfully ? completed.Result :
            new NewGameSaveScan(Array.Empty<NewGameSave>(), new[] { "Save scan failed." });
        ShowOptions();
        return true;
    }

    private void ShowOptions()
    {
        if (_scan is null) return;
        string title = Engine_OwnWords.Say(_scan.Errors.Count > 0 ? "REFII_F2_GOLDEN_COCK_UNREADABLE" : "REFII_F2_GOLDEN_COCK_TITLE");
        ShowPage(title, () => Finish(null));
        AddChoice(Engine_OwnWords.Say(_scan.CanSkipChildhood ? "REFII_F2_GOLDEN_COCK_SKIP" : "REFII_F2_GOLDEN_COCK_SKIP_NEEDS_ADULT"),
            () => ShowPosters(NewGameStart.Adulthood, null), _scan.CanSkipChildhood);
        bool completed = _scan.CanSkipChildhood && _scan.Completed.Any();
        AddChoice(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_NEW_GAME_PLUS"), ShowSources, completed);
        AddChoice(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_LEAVE"), () => Finish(null));
    }

    private void ShowSources()
    {
        var sources = _scan!.Completed.ToArray();
        int pages = Math.Max(1, (sources.Length + 1) / 2);
        _sourcePage = Math.Clamp(_sourcePage, 0, pages - 1);
        ShowPage(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_CHOOSE_HERO", _sourcePage + 1, pages), ShowOptions);
        foreach (NewGameSave source in sources.Skip(_sourcePage * 2).Take(2))
            AddChoice(source.Label, () => ShowPosters(NewGameStart.NewGamePlus, source.Directory));
        if (_sourcePage > 0) AddChoice(Engine_OwnWords.Say("REFII_MODBOX_PREVIOUS_PAGE"), () => { _sourcePage--; ShowSources(); });
        if (_sourcePage + 1 < pages) AddChoice(Engine_OwnWords.Say("REFII_MODBOX_NEXT_PAGE"), () => { _sourcePage++; ShowSources(); });
        AddChoice(Engine_OwnWords.Say("REFII_BACK"), ShowOptions);
    }

    private void ShowPosters(NewGameStart start, string? source)
    {
        Action back = start == NewGameStart.NewGamePlus ? ShowSources : ShowOptions;
        ShowPage(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_POSTERS_ASK"), back);
        AddChoice(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_POSTERS_DEREK"), () => Confirm(new(start, WantedPosterRecipient.Derek, source)));
        AddChoice(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_POSTERS_ARFUR"), () => Confirm(new(start, WantedPosterRecipient.Arfur, source)));
        AddChoice(Engine_OwnWords.Say("REFII_BACK"), back);
    }

    private void Confirm(NewGameSelection selection)
    {
        string title = selection.Start == NewGameStart.NewGamePlus
            ? Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_CONFIRM_PLUS")
            : Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_CONFIRM_SKIP");
        ShowPage(title, () => ShowPosters(selection.Start, selection.SourceDirectory));
        AddChoice(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_GO_BACK"), () => ShowPosters(selection.Start, selection.SourceDirectory));
        AddChoice(Engine_OwnWords.Say("REFII_F2_GOLDEN_COCK_BEGIN", selection.Posters?.ToString() ?? string.Empty), () => Finish(selection));
    }

    private void Finish(NewGameSelection? selection) => _answer?.Invoke(selection);
}
