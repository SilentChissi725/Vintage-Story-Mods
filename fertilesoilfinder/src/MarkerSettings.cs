using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

// The same file is used in all of Chissi123's marker mods.
namespace ChissiMarkers
{
    // One card on the "Map Markers" tab of Mod Settings Hub (if the player has that mod),
    // plus a chat command that does the same without it.
    public class MarkerSettings
    {
        const string Tab = "Map Markers";

        readonly ICoreClientAPI capi;
        readonly string modid, section;
        readonly List<Action<ITreeAttribute>> rows = new List<Action<ITreeAttribute>>();
        readonly Dictionary<string, Action<ITreeAttribute>> setters = new Dictionary<string, Action<ITreeAttribute>>();
        readonly Dictionary<string, long> armed = new Dictionary<string, long>();

        public MarkerSettings(ICoreClientAPI capi, string modid, string section)
        {
            this.capi = capi;
            this.modid = modid;
            this.section = section;
            capi.Event.RegisterEventBusListener(OnSchema, 0.5, "modsettingshub:schema");
            capi.Event.RegisterEventBusListener(OnSet, 0.5, "modsettingshub:set");
        }

        public void Switch(string key, string title, string desc, Func<bool> get, Action<bool> set)
        {
            rows.Add(root => Row(root, "switch", key, title, desc).SetBool("on", get()));
            setters[modid + ":" + key] = d => set(d.GetBool("value"));
        }

        public void Slider(string key, string title, string desc, int min, int max, int step, string format, Func<int> get, Action<int> set)
        {
            rows.Add(root =>
            {
                TreeAttribute t = Row(root, "slider", key, title, desc);
                t.SetInt("value", get());
                t.SetInt("min", min);
                t.SetInt("max", max);
                t.SetInt("step", step);
                t.SetInt("scale", 1);
                t.SetString("format", format);
            });
            setters[modid + ":" + key] = d => set(Math.Max(min, Math.Min(max, d.GetInt("int", get()))));
        }

        // confirm: the button has to be clicked twice
        public void Button(string key, string title, Func<string> desc, string label, bool confirm, Action click)
        {
            rows.Add(root => Row(root, "button", key, title, desc())["options"] =
                new StringArrayAttribute(new[] { confirm && Armed(key) ? "Click again" : label }));
            setters[modid + ":" + key] = d =>
            {
                if (confirm && !Armed(key)) { armed[key] = capi.ElapsedMilliseconds + 6000; return; }
                armed.Remove(key);
                click();
            };
        }

        bool Armed(string key) => armed.TryGetValue(key, out long until) && capi.ElapsedMilliseconds < until;

        // The rows every marker mod has
        public void Standard(MarkerBook book, string chatName, string what, string gone,
            Func<bool> getOn, Action<bool> setOn, Func<bool> getClean, Action<bool> setClean)
        {
            Switch("markers", "Map markers", "Mark " + what + " on the map. Off: no new markers, the ones you have stay.", getOn, setOn);
            Switch("clean", "Remove old markers", "Take a marker off the map when " + gone + ".", getClean, setClean);
            Button("clear", "Delete all markers", () =>
            {
                int n = book.Waiting();
                return n > 0 ? "Deleting, " + n + " to go. Open the map if this doesn't move."
                    : "Deletes " + Markers(book.Count()) + " made by this mod and turns marking off. Your own waypoints are left alone.";
            }, "Delete all", true, () => { setOn(false); book.RemoveAll(); });

            var words = capi.ChatCommands.Parsers;
            capi.ChatCommands.Create(chatName)
                .WithDescription("Markers for " + what + ": on, off, clear (delete all of this mod's markers)")
                .WithArgs(words.OptionalWordRange("action", "on", "off", "clear"))
                .HandleWith(args =>
                {
                    string action = args[0] as string ?? "";
                    if (action == "on") setOn(true);
                    if (action == "off") setOn(false);
                    if (action == "clear")
                    {
                        int n = book.Count();
                        setOn(false);
                        book.RemoveAll();
                        return TextCommandResult.Success("Deleting " + Markers(n) + ", marking is now off.");
                    }
                    return TextCommandResult.Success("Markers for " + what + " are " + (getOn() ? "on" : "off") + ", "
                        + book.Count() + " on the map. Use ." + chatName + " on, off or clear.");
                });
        }

        static string Markers(int n) => n + (n == 1 ? " marker" : " markers");

        TreeAttribute Row(ITreeAttribute root, string type, string key, string title, string desc)
        {
            var t = new TreeAttribute();
            int n = root.GetInt("n");
            root[n.ToString()] = t;
            root.SetInt("n", n + 1);
            t.SetString("tab", Tab);
            t.SetString("tabSub", "Markers on your map");
            t.SetString("tabAccent", "#5FC46B");
            t.SetInt("tabOrder", 60);
            t.SetString("section", section);
            t.SetString("type", type);
            t.SetString("key", modid + ":" + key);
            t.SetString("title", title);
            t.SetString("desc", desc);
            return t;
        }

        void OnSchema(string ev, ref EnumHandling handling, IAttribute data)
        {
            if (!(data is ITreeAttribute root)) return;
            foreach (var row in rows) row(root);
        }

        void OnSet(string ev, ref EnumHandling handling, IAttribute data)
        {
            if (!(data is ITreeAttribute d)) return;
            string key = d.GetString("key");
            if (key != null && setters.TryGetValue(key, out var set)) set(d);
        }
    }
}
