using ManeFfmpeg.UI.ViewModels;
using ManeFfmpeg.Core.Model;
using ManeFfmpeg.Core.Platforms;

namespace ManeFfmpeg.UI.Tests;

/// <summary>The preset editor asks before unsaved edits are lost.</summary>
public class PresetsViewModelTests
{
    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(20);
        Assert.True(condition());
    }

    private static (PresetsViewModel Vm, List<int> Asked) Edited(int answer)
    {
        var asked = new List<int>();
        var vm = new PresetsViewModel();
        vm.AskAboutEdits = () =>
        {
            asked.Add(answer);
            return Task.FromResult(answer);
        };
        vm.ListSelection = vm.Presets[0];
        vm.Arguments += " -metadata comment=edited";
        Assert.True(vm.IsModified);
        return (vm, asked);
    }

    [Fact]
    public void Edits_that_save_as_the_same_preset_are_not_unsaved()
    {
        var vm = new PresetsViewModel();
        vm.ListSelection = vm.Presets[0];
        vm.Name += " ";
        vm.Arguments = "  " + vm.Arguments + "\n";
        Assert.False(vm.IsModified);
        vm.Name += "x";
        Assert.True(vm.IsModified);
        vm.Name = vm.Name[..^1];
        Assert.False(vm.IsModified);
    }

    [Fact]
    public async Task Cancel_keeps_the_edits_and_the_selection()
    {
        var (vm, asked) = Edited(answer: 2);
        var edited = vm.Selected;
        vm.ListSelection = vm.Presets[1];
        await Until(() => asked.Count == 1);
        await Task.Delay(50);
        Assert.Same(edited, vm.Selected);
        Assert.True(vm.IsModified);
        Assert.EndsWith("comment=edited", vm.Arguments);
    }

    [Fact]
    public async Task Dont_save_switches_and_drops_the_edits()
    {
        var (vm, _) = Edited(answer: 1);
        var other = vm.Presets[1];
        vm.ListSelection = other;
        await Until(() => vm.Selected == other);
        Assert.False(vm.IsModified);
        Assert.DoesNotContain(vm.Presets, p => p.Arguments.EndsWith("comment=edited"));
    }

    [Fact]
    public async Task Save_keeps_the_edits_and_switches()
    {
        var (vm, _) = Edited(answer: 0);
        var editedId = vm.Selected!.Id;
        var otherId = vm.Presets[1].Id;
        Assert.True(await vm.ResolveEditsAsync());
        Assert.Contains(vm.Presets, p => p.Id == editedId && p.Arguments.EndsWith("comment=edited"));
        Assert.False(vm.IsModified);
        vm.ListSelection = vm.Presets.First(p => p.Id == otherId);
        Assert.Equal(otherId, vm.Selected!.Id);
        // Put the preset back for the other tests sharing the store.
        vm.ListSelection = vm.Presets.First(p => p.Id == editedId);
        vm.Arguments = vm.Arguments.Replace(" -metadata comment=edited", "");
        Assert.True(await vm.ResolveEditsAsync());
    }

    [Fact]
    public async Task Saving_doesnt_ask_when_the_list_is_refilled()
    {
        var (vm, asked) = Edited(answer: 2);
        var editedId = vm.Selected!.Id;
        // Like the ListBox: clearing its items clears its selection, which reaches the view model.
        vm.Presets.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                vm.ListSelection = null;
        };
        vm.SaveCommand.Execute(null);
        await Task.Delay(100);
        Assert.Empty(asked);
        Assert.False(vm.IsModified);
        Assert.Equal(editedId, vm.Selected?.Id);
        // Put the preset back for the other tests sharing the store.
        vm.Arguments = vm.Arguments.Replace(" -metadata comment=edited", "");
        vm.SaveCommand.Execute(null);
    }

    [Fact]
    public async Task Refilling_the_list_reselects_an_unchanged_preset()
    {
        var vm = new PresetsViewModel();
        vm.ListSelection = vm.Presets.First(p => p.Id == Preset.PlaneCopy.Id);
        var announced = 0;
        vm.PropertyChanged += (_, e) => announced += e.PropertyName == nameof(vm.ListSelection) ? 1 : 0;
        await vm.RestoreBuiltInsCommand.ExecuteAsync(null);
        Assert.Equal(Preset.PlaneCopy.Id, vm.ListSelection?.Id);
        Assert.True(announced > 0);
    }

    [Fact]
    public async Task Restoring_built_ins_asks_first()
    {
        var confirm = false;
        var vm = new PresetsViewModel { ConfirmRestore = () => Task.FromResult(confirm) };
        var builtIn = Preset.PlaneCopy;
        vm.ListSelection = vm.Presets.First(p => p.Id == builtIn.Id);
        vm.Name = "renamed";
        vm.SaveCommand.Execute(null);

        await vm.RestoreBuiltInsCommand.ExecuteAsync(null);
        Assert.Equal("renamed", vm.Presets.First(p => p.Id == builtIn.Id).Name);

        confirm = true;
        await vm.RestoreBuiltInsCommand.ExecuteAsync(null);
        Assert.Equal(builtIn.Name, vm.Presets.First(p => p.Id == builtIn.Id).Name);
    }

    [Fact]
    public void Moving_a_preset_keeps_it_selected_with_its_edits()
    {
        var vm = new PresetsViewModel();
        var first = vm.Presets[0];
        vm.ListSelection = first;
        Assert.False(vm.MoveUpCommand.CanExecute(null));
        vm.Arguments += " -metadata comment=moved";

        vm.MoveDownCommand.Execute(null);
        Assert.Equal(first.Id, vm.Presets[1].Id);
        Assert.Equal(first.Id, vm.ListSelection?.Id);
        Assert.True(vm.IsModified);
        Assert.EndsWith("comment=moved", vm.Arguments);

        vm.MoveUpCommand.Execute(null);
        Assert.Equal(first.Id, vm.Presets[0].Id);
        vm.RevertCommand.Execute(null);
    }

    [Fact]
    public void Dropping_a_preset_puts_it_at_the_drop_index()
    {
        var vm = new PresetsViewModel();
        var first = vm.Presets[0];
        vm.ListSelection = first;
        vm.MoveSelectedTo(vm.Presets.Count - 1);
        Assert.Equal(first.Id, vm.Presets[^1].Id);
        Assert.Equal(first.Id, vm.ListSelection?.Id);
        vm.MoveSelectedTo(0);
        Assert.Equal(first.Id, vm.Presets[0].Id);
    }

    [Fact]
    public async Task Audio_tab_lists_and_adds_audio_presets_only()
    {
        var vm = new PresetsViewModel();
        Assert.All(vm.Presets, p => Assert.Equal(PresetKind.Video, p.Kind));
        vm.KindIndex = 1;
        Assert.True(vm.IsAudio);
        Assert.Equal(Preset.ExtractAudio.Id, vm.Presets[0].Id);
        Assert.Equal(Preset.ExtractAudio.Id, vm.Selected?.Id);
        Assert.All(vm.Presets, p => Assert.Equal(PresetKind.Audio, p.Kind));
        Assert.Contains("m4a", vm.ExtensionSuggestions);
        Assert.Contains("audio codec", vm.Analysis);

        await vm.AddCommand.ExecuteAsync(null);
        var added = vm.Selected!;
        Assert.Equal(PresetKind.Audio, added.Kind);
        Assert.Equal(added.Id, vm.Presets[^1].Id);
        vm.DeleteCommand.Execute(null);
        Assert.DoesNotContain(vm.Presets, p => p.Id == added.Id);
        vm.KindIndex = 0;
        Assert.All(vm.Presets, p => Assert.Equal(PresetKind.Video, p.Kind));
    }

    [Fact]
    public async Task Switching_tabs_with_edits_asks_first()
    {
        var (vm, asked) = Edited(answer: 2);
        var edited = vm.Selected;
        vm.KindIndex = 1;
        await Until(() => asked.Count == 1);
        await Task.Delay(50);
        Assert.Equal(0, vm.KindIndex);
        Assert.Same(edited, vm.Selected);
        Assert.True(vm.IsModified);
        vm.RevertCommand.Execute(null);
    }

    [Fact]
    public async Task Adding_a_preset_asks_first()
    {
        var (vm, asked) = Edited(answer: 2);
        var count = vm.Presets.Count;
        await vm.AddCommand.ExecuteAsync(null);
        Assert.Single(asked);
        Assert.Equal(count, vm.Presets.Count);
    }

    private sealed class FakeQuickActions : IQuickActions
    {
        public string MenuName => "Quick Actions";
        public string HowToUse => "Right-click videos → this preset's name";
        public Dictionary<string, string> Installed { get; } = [];
        public bool IsInstalled(string presetId) => Installed.ContainsKey(presetId);
        public bool Broken { get; set; }

        public void Install(Preset preset)
        {
            if (Broken)
                throw new UnauthorizedAccessException("read-only");
            Installed[preset.Id] = preset.Name;
        }

        public void Remove(string presetId)
        {
            if (Broken)
                throw new IOException("busy");
            Installed.Remove(presetId);
        }

        public void RemoveAll() => Installed.Clear();
    }

    [Fact]
    public void Without_quick_actions_the_button_is_hidden()
    {
        Assert.False(new PresetsViewModel(quickActions: null).HasQuickActions);
    }

    [Fact]
    public void A_preset_is_added_to_quick_actions_renamed_with_it_and_removed_with_it()
    {
        var actions = new FakeQuickActions();
        var vm = new PresetsViewModel(actions);
        Assert.True(vm.HasQuickActions);
        vm.AddCommand.Execute(null);
        var id = vm.Selected!.Id;
        Assert.False(vm.IsQuickAction);
        Assert.Equal("Add to Quick Actions", vm.QuickActionText);

        vm.ToggleQuickActionCommand.Execute(null);
        Assert.True(vm.IsQuickAction);
        Assert.Equal("Remove from Quick Actions", vm.QuickActionText);
        Assert.Equal("New preset", actions.Installed[id]);

        vm.Name = "Renamed";
        vm.SaveCommand.Execute(null);
        Assert.Equal("Renamed", actions.Installed[id]);
        Assert.True(vm.IsQuickAction);

        vm.ToggleQuickActionCommand.Execute(null);
        Assert.False(vm.IsQuickAction);
        Assert.Empty(actions.Installed);

        vm.ToggleQuickActionCommand.Execute(null);
        vm.DeleteCommand.Execute(null);
        Assert.Empty(actions.Installed);
    }

    [Fact]
    public void A_menu_item_that_cant_be_renamed_or_removed_is_shown_in_the_warnings()
    {
        var actions = new FakeQuickActions();
        var vm = new PresetsViewModel(actions);
        vm.AddCommand.Execute(null);
        var id = vm.Selected!.Id;
        vm.ToggleQuickActionCommand.Execute(null);
        actions.Broken = true;

        vm.Name = "Renamed";
        vm.SaveCommand.Execute(null);
        Assert.Equal("Renamed", vm.Selected!.Name);
        Assert.Contains("rename “New preset” to “Renamed”", vm.Warnings);
        Assert.Contains("read-only", vm.Warnings);

        vm.DeleteCommand.Execute(null);
        Assert.DoesNotContain(vm.Presets, p => p.Id == id);
        Assert.Contains("remove “Renamed” from Quick Actions", vm.Warnings);
        Assert.Contains("busy", vm.Warnings);

        // Selecting another preset clears the message.
        vm.ListSelection = vm.Presets.First(p => p != vm.Selected);
        Assert.DoesNotContain("busy", vm.Warnings);
    }
}
