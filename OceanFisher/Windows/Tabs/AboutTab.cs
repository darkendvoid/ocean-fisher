using Dalamud.Bindings.ImGui;
using OceanFisher.UI;

namespace OceanFisher.Windows.Tabs;

/// <summary>About: what the plugin does, commands, and credit for the data it stands on.</summary>
internal sealed class AboutTab
{
    private readonly Plugin plugin;

    public AboutTab(Plugin plugin) => this.plugin = plugin;

    public void Draw()
    {
        Widgets.SectionHeader($"Ocean Fisher {plugin.Version}");
        Wrapped("Ocean fishing end to end with no profiles to make. It picks a voyage from the game's schedule, pauses Automator, switches to your " +
                "Fisher gearset, travels to Limsa Lominsa, tops up bait, registers with Dryskthota and boards. On deck it walks to the railing and " +
                "fishes all three stops with a strategy built from fish data, for the goal you choose: Points, Missing from fish log, or Leveling. " +
                "Afterwards it desynthesizes the catch (never legendary fish), restores your gearset and resumes Automator. By darkendvoid, AGPL-3.0-or-later.");

        ImGui.Spacing();
        Widgets.SectionHeader("Requirements");
        Wrapped("Lifestream and MappingTheRealm (or the obsolete vnavmesh) are required. Automator (paused and resumed around a voyage) and AutoHook (switched off while fishing) are optional.");

        ImGui.Spacing();
        Widgets.SectionHeader("Commands");
        Command("/oceanfisher  (/ofish)", "open or close this window");
        Command("/oceanfisher go", "start the next voyage now (waits at the dock if boarding hasn't opened)");
        Command("/oceanfisher stop", "stop, close the NPC windows and hand everything back");
        Command("/oceanfisher pause", "pause or resume the fishing aboard");
        Command("/oceanfisher fish", "fish only: for a voyage you boarded yourself");
        Command("/oceanfisher auto on|off", "join voyages automatically");

        ImGui.Spacing();
        Widgets.SectionHeader("Data and credits");
        Wrapped("Fish points, bite windows, baits and the voyage pattern come from other people's work. Thank you to:");
        ImGui.BulletText("pf-n.co ocean fishing (Lulu's Tools, by Lulu Pillow): per-spot fish data, points and bite times.");
        ImGui.BulletText("Tyo'to Tayuun's Ocean Fishing Spreadsheet: the community data behind it.");
        ImGui.BulletText("Teamcraft bite data, via AutoHook (BSD-3): bite times, tugs, mooch chains and intuition requirements.");
        ImGui.Spacing();
        Wrapped("The Thavnairian coast (the newest second-line routes) is in Teamcraft's data only, without points or Double / Triple Hook yields. " +
                "Those points are estimates until the plugin has seen them in play; the Fish tab shows them dimmed with a ~.");
    }

    private static void Wrapped(string text)
    {
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    private static void Command(string command, string what)
    {
        ImGui.TextColored(Theme.Accent, command);
        ImGui.SameLine();
        ImGui.TextDisabled(what);
    }
}
