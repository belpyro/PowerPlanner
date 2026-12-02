using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KSP.UI.Screens;
using UnityEngine;

namespace PowerPlanner
{
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public sealed class EditorWindow : MonoBehaviour
    {
        private sealed class Edit
        {
            internal Schedule Mode;
            internal string Idle = "", Active = "", Start = "0", Length = "20";
        }

        private const string LockName = "PowerPlannerEditor";
        private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
        private static readonly Schedule[] Modes =
        {
            Schedule.Off, Schedule.Always, Schedule.Light, Schedule.Shadow,
            Schedule.Interval, Schedule.LightWindow, Schedule.ShadowWindow
        };
        private static readonly string[] ModeLabels =
        {
            "Выключен / ожидание / сон", "Весь виток", "Только на свету", "Только в тени",
            "Интервал от начала витка", "От выхода на свет", "От входа в тень"
        };
        private readonly Dictionary<string, Edit> edits = new Dictionary<string, Edit>();
        private readonly HashSet<string> comparison = new HashSet<string>();
        private ApplicationLauncherButton launcher;
        private Texture2D icon;
        private Rect window = new Rect(60, 80, 680, 720);
        private Vector2 scroll;
        private bool visible, hidden, locked, refresh = true, recalculate = true, exact, stored;
        private int screen, bodyIndex, orbits = 1, listPage;
        private bool orbitSettings, manualSettings;
        private string selected, settingsError, issue, modePicker;
        private string peri = "400", apo = "400", initial = "100", orientation = "100", inclination = "0",
            node = "0", argument = "0", offsetDays = "0", manualLoad = "0", manualSolar = "0";
        private CraftReader craft;
        private CraftReader.Inventory inventory;
        private CelestialBody[] bodies = new CelestialBody[0];
        private OrbitPlan orbit;
        private Result result;
        private List<Segment> segments;
        private List<(string title, Result result)> compared = new List<(string, Result)>();
        private GUIStyle heading, wrap, secondary, goodStatus, warningStatus;
        private GUISkin previousSkin;
        private float nextRefresh;
        private CelestialBody star;

        private void Awake()
        {
            GameEvents.onGUIApplicationLauncherReady.Add(CreateButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(RemoveButton);
            GameEvents.onEditorShipModified.Add(ShipModified);
            GameEvents.onHideUI.Add(Hide);
            GameEvents.onShowUI.Add(Show);
        }

        private void Start() => CreateButton();

        private void OnDestroy()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(CreateButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(RemoveButton);
            GameEvents.onEditorShipModified.Remove(ShipModified);
            GameEvents.onHideUI.Remove(Hide);
            GameEvents.onShowUI.Remove(Show);
            SetLock(false);
            RemoveButton();
            if (icon != null) Destroy(icon);
        }

        private void CreateButton()
        {
            if (launcher != null || ApplicationLauncher.Instance == null || !ApplicationLauncher.Ready) return;
            if (icon == null)
            {
                icon = new Texture2D(38, 38, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
                var pixels = new Color[38 * 38];
                for (var y = 0; y < 38; ++y)
                for (var x = 0; x < 38; ++x)
                {
                    var battery = x >= 5 && x <= 31 && y >= 10 && y <= 27;
                    var terminal = x >= 31 && x <= 34 && y >= 15 && y <= 22;
                    var cells = x >= 8 && x <= 28 && y >= 13 && y <= 24 && (x - 8) % 7 < 5;
                    pixels[y * 38 + x] = cells ? new Color(.45f, .89f, .63f) :
                        battery || terminal ? new Color(.82f, .89f, .93f) : Color.clear;
                }
                icon.SetPixels(pixels);
                icon.Apply();
            }
            launcher = ApplicationLauncher.Instance.AddModApplication(Open, Close, null, null, null, null,
                ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH, icon);
        }

        private void RemoveButton()
        {
            if (launcher != null && ApplicationLauncher.Instance != null)
                ApplicationLauncher.Instance.RemoveModApplication(launcher);
            launcher = null;
        }

        private void Open() { visible = true; refresh = true; }
        private void Close() { visible = false; SetLock(false); }
        private void Hide() { hidden = true; SetLock(false); }
        private void Show() { hidden = false; }
        private void ShipModified(ShipConstruct _) => refresh = true;

        private void SetLock(bool value)
        {
            if (locked == value) return;
            locked = value;
            if (value) InputLockManager.SetControlLock(ControlTypes.EDITOR_LOCK, LockName);
            else InputLockManager.RemoveControlLock(LockName);
        }

        private void Update()
        {
            if (!visible || hidden) return;
            var mouse = Input.mousePosition;
            SetLock(window.Contains(new Vector2(mouse.x, Screen.height - mouse.y)));
            if (Time.unscaledTime >= nextRefresh)
            {
                nextRefresh = Time.unscaledTime + 1f;
                refresh = true;
            }
            try
            {
                if (refresh) ReadCraft();
                if (recalculate) Calculate();
            }
            catch (Exception ex)
            {
                result = null;
                issue = "Ошибка чтения корабля. Подробности в KSP.log.";
                Debug.LogWarning("[PowerPlanner] " + ex);
                refresh = recalculate = false;
            }
        }

        private void ReadCraft()
        {
            refresh = false;
            recalculate = true;
            issue = null;
            if (bodies.Length == 0 && FlightGlobals.Bodies != null)
            {
                var home = FlightGlobals.GetHomeBody();
                star = home;
                while (star != null && star.referenceBody != null && star.referenceBody != star)
                    star = star.referenceBody;
                bodies = FlightGlobals.Bodies.Where(b => b != star && b.gravParameter > 0 && !b.isStar).ToArray();
                bodyIndex = Math.Max(0, Array.IndexOf(bodies, home));
            }
            var ship = EditorLogic.fetch?.ship;
            if (ship == null || ship.parts.Count == 0)
            {
                craft = null;
                inventory = null;
                return;
            }
            craft = new CraftReader(ship);
            var configuration = craft.Configurations.FirstOrDefault(c => c.Key == selected) ?? craft.Configurations[0];
            selected = configuration.Key;
            inventory = craft.Read(configuration);
        }

        private void Calculate()
        {
            recalculate = false;
            result = null;
            settingsError = null;
            compared.Clear();
            if (inventory == null || bodies.Length == 0) return;
            if (!TryNumber(peri, 0, 1e8, out var pe) || !TryNumber(apo, pe, 1e8, out var ap) ||
                !TryNumber(initial, 0, 100, out var charge) || !TryNumber(orientation, 0, 100, out var exposure) ||
                !TryNumber(manualLoad, 0, 1e9, out var load) || !TryNumber(manualSolar, 0, 1e9, out var solar))
            {
                settingsError = "Проверьте высоты, начальный заряд, освещённость и ручную мощность.";
                return;
            }
            var inc = 0d;
            var lan = 0d;
            var arg = 0d;
            var days = 0d;
            if (exact && (!TryNumber(inclination, 0, 180, out inc) || !TryNumber(node, 0, 360, out lan) ||
                !TryNumber(argument, 0, 360, out arg) || !TryNumber(offsetDays, -36525, 36525, out days)))
            {
                settingsError = "Проверьте углы орбиты и смещение даты.";
                return;
            }
            var body = bodies[bodyIndex];
            var epoch = Planetarium.GetUniversalTime() + days * 86400;
            var key = (body, pe, ap, exact, (inc, lan, arg), epoch);
            if (orbit == null || !orbitKey.Equals(key))
            {
                orbit = OrbitPlan.Calculate(body, star, pe, ap, exact, inc, lan, arg, epoch);
                orbitKey = key;
            }
            if (pe * 1000 < body.atmosphereDepth)
                settingsError = "Перицентр в атмосфере. График предполагает неизменную орбиту.";
            result = Evaluate(inventory, charge, exposure, load, solar, out segments);
            if (screen != 2) return;
            foreach (var cfg in craft.Configurations.Where(c => comparison.Contains(c.Key)))
            {
                var contents = cfg.Key == selected ? inventory : craft.Read(cfg);
                var estimate = Evaluate(contents, charge, exposure, load, solar, out _);
                compared.Add((cfg.Title, estimate));
            }
        }

        private (CelestialBody, double, double, bool, (double, double, double), double) orbitKey;

        private Result Evaluate(CraftReader.Inventory contents, double charge, double exposure, double load, double solar,
            out List<Segment> intervals)
        {
            var loads = contents.Loads.Select(original =>
            {
                if (!edits.TryGetValue(original.Id, out var edit)) return original;
                var updated = original.Copy();
                updated.Mode = edit.Mode;
                if (edit.Active != "") updated.Active = TryNumber(edit.Active, 0, 1e9, out var active) ? active : (double?)null;
                if (edit.Idle != "") updated.Idle = TryNumber(edit.Idle, 0, 1e9, out var idle) ? idle : (double?)null;
                if (TryNumber(edit.Start, 0, 1e8, out var start)) updated.Start = start * 60;
                if (TryNumber(edit.Length, 0, 1e8, out var length)) updated.Length = length * 60;
                if (updated.Mode == Schedule.Interval && !TryNumber(edit.Start, 0, 1e8, out _))
                    updated.Active = null;
                if (UsesDuration(updated.Mode) && !TryNumber(edit.Length, 0, 1e8, out _))
                    updated.Active = null;
                return updated;
            }).ToList();
            if (load > 0) loads.Add(CraftReader.New("", "", Kind.Manual, 0, load, Schedule.Always, null));
            if (solar > 0) loads.Add(CraftReader.New("", "", Kind.Solar, 0, solar, Schedule.Always, null));
            var fraction = stored && contents.Capacity > 0 ? Math.Max(0, Math.Min(1, contents.Stored / contents.Capacity)) : charge / 100;
            intervals = Simulation.Build(orbit.Phases, loads, exposure / 100, out var incomplete);
            var estimate = Simulation.Run(intervals, contents.Capacity, fraction, orbits);
            estimate.Incomplete = incomplete || contents.Notes.Any(n => n.StartsWith("Для экипажа") || n.StartsWith("Проверьте режим"));
            return estimate;
        }

        private void OnGUI()
        {
            if (!visible || hidden) return;
            var skin = HighLogic.Skin;
            if (skin != null) GUI.skin = skin;
            if (previousSkin != GUI.skin)
            {
                previousSkin = GUI.skin;
                heading = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
                wrap = new GUIStyle(GUI.skin.label) { wordWrap = true };
                secondary = new GUIStyle(wrap) { fontSize = 11, normal = { textColor = new Color(.72f, .79f, .84f) } };
                goodStatus = new GUIStyle(wrap) { fontStyle = FontStyle.Bold, normal = { textColor = new Color(.52f, .92f, .70f) } };
                warningStatus = new GUIStyle(goodStatus) { normal = { textColor = new Color(1, .72f, .48f) } };
            }
            window.width = Mathf.Min(680, Mathf.Max(280, Screen.width - 16));
            window.height = Mathf.Min(720, Mathf.Max(260, Screen.height - 16));
            window.x = Mathf.Clamp(window.x, 0, Mathf.Max(0, Screen.width - window.width));
            window.y = Mathf.Clamp(window.y, 0, Mathf.Max(0, Screen.height - window.height));
            window = GUILayout.Window(GetInstanceID(), window, DrawWindow, "Энергопланировщик");
        }

        private void DrawWindow(int _)
        {
            if (GUI.Button(new Rect(window.width - 28, 4, 23, 21), "×")) { Close(); launcher?.SetFalse(false); }
            GUI.DragWindow(new Rect(0, 0, window.width - 33, 25));
            if (issue != null) GUILayout.Label(issue, wrap);
            if (craft == null || inventory == null)
            {
                GUILayout.Label("Добавьте детали корабля в редакторе.", wrap);
                return;
            }
            var cfg = Math.Max(0, craft.Configurations.FindIndex(c => c.Key == selected));
            if (Selector("Аппарат", craft.Configurations[cfg].Title, cfg, craft.Configurations.Count, out var next))
            {
                selected = craft.Configurations[next].Key;
                listPage = 0;
                modePicker = null;
                refresh = true;
            }
            var tab = GUILayout.Toolbar(screen, new[] { "Сводка", "Потребители", "Сравнение" });
            if (tab != screen) { screen = tab; scroll = Vector2.zero; recalculate = true; }
            scroll = GUILayout.BeginScrollView(scroll);
            switch (screen)
            {
                case 0: DrawSummary(); break;
                case 1: DrawLoads(); break;
                case 2: DrawComparison(); break;
            }
            GUILayout.EndScrollView();
        }

        private void DrawSummary()
        {
            var body = bodies.Length > 0 ? bodies[bodyIndex].bodyName : "—";
            GUILayout.BeginHorizontal();
            orbitSettings = GUILayout.Toggle(orbitSettings, "Орбита · " + body + " · " + peri + " × " + apo + " км", GUI.skin.button);
            if (!stored) Field("Начальный заряд, %", ref initial, 8, 125);
            else GUILayout.Label("Заряд из редактора", wrap, GUILayout.Width(125));
            GUILayout.EndHorizontal();
            if (orbitSettings) DrawOrbitSettings();
            DrawQuickLoads();
            if (settingsError != null) GUILayout.Label(settingsError, wrap);
            if (result == null)
            {
                DrawManualSettings();
                return;
            }

            string status;
            string detail;
            if (result.Loss.HasValue)
            {
                status = "Заряд иссякнет";
                detail = "До разряда " + Duration(result.Loss.Value) + " от начала графика.";
            }
            else if (result.RepeatingLoss)
            {
                status = "При повторении сценария возможен разряд";
                detail = "Баланс " + Wh(result.Balance) + " за виток.";
            }
            else
            {
                status = "Заряда хватает в заданном сценарии";
                detail = "После первого витка останется " + Percent(result.EndCharge, inventory.Capacity) + ".";
            }
            GUILayout.BeginVertical(GUI.skin.box);
            if (result.Incomplete) status = "Предварительная оценка · " + status;
            GUILayout.Label(status, result.Loss.HasValue || result.RepeatingLoss || result.Incomplete ? warningStatus : goodStatus);
            GUILayout.Label(detail, wrap);
            if (result.Incomplete) GUILayout.Label("Оценка неполная. Проверьте исходные данные во вкладке «Потребители».", secondary);
            GUILayout.EndVertical();

            GUILayout.BeginHorizontal();
            Readout("Пик расхода", W(result.PeakLoad));
            Readout("Панели на свету", W(result.PeakSolar));
            Readout("Аккумуляторы", Wh(inventory.Capacity));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label(orbits == 1 ? "Заряд за виток, %" : "Заряд за " + orbits + " вит., %", heading);
            GUILayout.FlexibleSpace();
            GUILayout.Label("Мин. " + Percent(result.Minimum, inventory.Capacity), heading);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Тень · " + Duration(orbit.Shadow), secondary);
            GUILayout.FlexibleSpace();
            GUILayout.Label("Солнце · " + Duration(orbit.Period - orbit.Shadow), secondary);
            GUILayout.EndHorizontal();
            DrawChart();
            GUILayout.BeginHorizontal();
            GUILayout.Label("0 мин", secondary);
            GUILayout.FlexibleSpace();
            GUILayout.Label(Duration(orbit.Period * orbits), secondary);
            GUILayout.EndHorizontal();
            if (segments.Any(s => s.Transmitting))
                GUILayout.Label("Фиолетовая полоса — передача данных", secondary);
            GUILayout.BeginHorizontal();
            Readout("На выходе из тени", double.IsNaN(result.Dawn) ? "—" : Percent(result.Dawn, inventory.Capacity));
            Readout("К концу витка", Percent(result.EndCharge, inventory.Capacity));
            Readout(orbit.Shadow <= 0 ? "До полного от начала" : "До полного от выхода из тени",
                result.FullAfterDawn.HasValue ? Duration(result.FullAfterDawn.Value) :
                    double.IsNaN(result.Dawn) && orbit.Shadow > 0 ? "—" : "Дольше светового участка");
            GUILayout.EndHorizontal();
            DrawBatteryRecommendation();
            if (result.DarkRuntime.HasValue)
                GUILayout.Label("От полного заряда при пиковом расходе в тени  " + Duration(result.DarkRuntime.Value), secondary);
            GUILayout.Label("Баланс " + Wh(result.Balance) + " / виток", secondary);
            if (orbit.Exact)
                GUILayout.Label("Начало в перицентре · UT " + F(orbit.Epoch) + " с. Следующие витки повторяют освещение первого.", secondary);
            DrawManualSettings();
        }

        private void DrawOrbitSettings()
        {
            if (bodies.Length > 0 && Selector("Тело", bodies[bodyIndex].bodyName, bodyIndex, bodies.Length, out var index))
            { bodyIndex = index; recalculate = true; }
            GUILayout.BeginHorizontal();
            Field("Перицентр, км", ref peri);
            Field("Апоцентр, км", ref apo);
            Field("Свет на панелях, %", ref orientation);
            GUILayout.EndHorizontal();
            var geo = GUILayout.Toolbar(exact ? 1 : 0, new[] { "Тень у апоцентра", "Ориентация и дата" });
            if ((geo == 1) != exact) { exact = geo == 1; recalculate = true; }
            if (exact)
            {
                GUILayout.BeginHorizontal();
                Field("Наклонение, °", ref inclination);
                Field("Долгота узла, °", ref node);
                Field("Аргумент перицентра, °", ref argument);
                Field("Дней от даты игры", ref offsetDays);
                GUILayout.EndHorizontal();
            }
            Toggle("Заряд из редактора", ref stored);
            if (Selector("Горизонт", orbits + " вит.", orbits - 1, 12, out var count)) { orbits = count + 1; recalculate = true; }
        }

        private void Readout(string label, string value)
        {
            GUILayout.BeginVertical(GUILayout.ExpandWidth(true));
            GUILayout.Label(label, secondary);
            GUILayout.Label(value, heading);
            GUILayout.EndVertical();
        }

        private void DrawQuickLoads()
        {
            GUILayout.Label("Потребители", heading);
            var quickKinds = new[] { Kind.Avionics, Kind.Antenna, Kind.Experiment };
            foreach (var kind in quickKinds)
            {
                var items = inventory.Loads.Where(l => l.Kind == kind).ToArray();
                if (items.Length == 0) continue;
                DrawLoad(items[0], false, "quick");
                if (items.Length > 1)
                    GUILayout.Label("Ещё " + (items.Length - 1) + " · «Потребители»", secondary);
            }
        }

        private void DrawManualSettings()
        {
            manualSettings = GUILayout.Toggle(manualSettings, "Исходные данные и ручной ввод", GUI.skin.button);
            if (manualSettings) DrawLoads();
        }

        private void DrawBatteryRecommendation()
        {
            var capacity = inventory.Capacity;
            var avionics = inventory.ProceduralAvionicsCapacity;
            var hasAvionics = inventory.ProceduralBatteryCount > 0;
            GUILayout.Label(hasAvionics ? "Батарея процедурной авионики · кДж" : "Рекомендация по аккумуляторам · кДж", heading);
            if (hasAvionics)
                GUILayout.Label("Сейчас в авионике " + Kj(avionics) + " · В остальных деталях " +
                    Kj(Math.Max(0, capacity - avionics)), secondary);
            if (result.MinimumShadowStorage.HasValue)
                DrawBatteryTarget("Чтобы пережить тень с полным зарядом", result.MinimumShadowStorage.Value, hasAvionics);
            if (result.MinimumCycleStorage.HasValue)
            {
                DrawBatteryTarget("Для повторяющихся витков", result.MinimumCycleStorage.Value, hasAvionics);
                if (result.ExtraSolar.GetValueOrDefault() > 0)
                    GUILayout.Label("Для этого также нужно +" + W(result.ExtraSolar.Value) + " фактической выработки на свету.", wrap);
            }
            else
                GUILayout.Label("При таком балансе нужен источник питания, работающий в тени.", wrap);
            if (inventory.ProceduralBatteryCount > 1)
                GUILayout.Label("Значение суммарное для " + inventory.ProceduralBatteryCount + " блоков авионики.", secondary);
        }

        private void DrawBatteryTarget(string label, double minimum, bool hasAvionics)
        {
            var target = hasAvionics
                ? Simulation.AvionicsTargetKj(minimum, inventory.Capacity, inventory.ProceduralAvionicsCapacity)
                : Simulation.RoundUpKj(minimum);
            var extra = Simulation.RoundUpKj(minimum - inventory.Capacity);
            GUILayout.Label(label + "  ·  от " + F(target) + " кДж" +
                (extra > 0 ? "  (добавить " + F(extra) + " кДж)" : "  ·  минимум покрыт"), wrap);
        }

        private void DrawChart()
        {
            var rect = GUILayoutUtility.GetRect(50, 110, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            var period = orbit.Period;
            var total = orbits * period;
            var old = GUI.color;
            Box(rect, new Color(.11f, .16f, .20f));
            for (var i = 0; i < orbits; ++i)
            {
                DrawBands(rect, segments, i * period, total, false);
                DrawBands(rect, segments, i * period, total, true);
            }
            for (var i = 0; i < 3; ++i)
                Box(new Rect(rect.x, rect.y + 5 + (rect.height - 10) * i / 2, rect.width, 1), new Color(.30f, .37f, .43f));
            var denominator = Math.Max(1e-12, inventory.Capacity);
            var color = result.Loss.HasValue ? new Color(1, .59f, .36f) : new Color(.46f, .91f, .67f);
            for (var i = 1; i < result.Samples.Count; ++i)
            {
                var a = result.Samples[i - 1];
                var b = result.Samples[i];
                while (i + 1 < result.Samples.Count)
                {
                    var c = result.Samples[i + 1];
                    var expected = a.Charge + (c.Charge - a.Charge) * (b.Time - a.Time) / (c.Time - a.Time);
                    if (Math.Abs(expected - b.Charge) > denominator / rect.height / 4) break;
                    b = c;
                    ++i;
                }
                var x0 = rect.x + rect.width * (float)(a.Time / total);
                var x1 = rect.x + rect.width * (float)(b.Time / total);
                var y0 = rect.yMax - 5 - (rect.height - 10) * (float)(a.Charge / denominator);
                var y1 = rect.yMax - 5 - (rect.height - 10) * (float)(b.Charge / denominator);
                var dx = x1 - x0;
                var dy = y1 - y0;
                if (dx == 0 && dy == 0) continue;
                var matrix = GUI.matrix;
                GUIUtility.RotateAroundPivot(Mathf.Atan2(dy, dx) * Mathf.Rad2Deg, new Vector2(x0, y0));
                Box(new Rect(x0, y0 - 1, Mathf.Sqrt(dx * dx + dy * dy) + 0.3f, 2), color);
                GUI.matrix = matrix;
            }
            GUI.color = old;
        }

        private static void DrawBands(Rect rect, List<Segment> intervals, double offset, double total, bool radio)
        {
            for (var i = 0; i < intervals.Count; ++i)
            {
                var interval = intervals[i];
                if (radio ? !interval.Transmitting : interval.Light) continue;
                var start = interval.Start;
                while (i + 1 < intervals.Count && (radio ? intervals[i + 1].Transmitting : !intervals[i + 1].Light))
                    interval = intervals[++i];
                var x = rect.x + rect.width * (float)((offset + start) / total);
                var width = rect.width * (float)((interval.End - start) / total);
                if (radio) Box(new Rect(x, rect.y + 3, width, 3), new Color(.75f, .53f, .91f));
                else Box(new Rect(x, rect.y, width, rect.height), new Color(.05f, .08f, .12f));
            }
        }

        private static void Box(Rect rect, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
        }

        private void DrawLoads()
        {
            GUILayout.BeginHorizontal();
            Field("Доп. расход, Вт", ref manualLoad);
            Field("Доп. панели у Земли, Вт", ref manualSolar);
            GUILayout.EndHorizontal();
            foreach (var note in inventory.Notes) GUILayout.Label(note, wrap);
            var loads = inventory.Loads.OrderBy(l => l.Kind).ToArray();
            const int pageSize = 9;
            var pages = Math.Max(1, (loads.Length + pageSize - 1) / pageSize);
            listPage = Math.Min(listPage, pages - 1);
            if (pages > 1 && Selector("Страница", (listPage + 1) + " / " + pages, listPage, pages, out var page)) listPage = page;
            foreach (var load in loads.Skip(listPage * pageSize).Take(pageSize))
                DrawLoad(load, true, "detail");
        }

        private void DrawLoad(Load load, bool details, string area)
        {
            if (!edits.TryGetValue(load.Id, out var edit)) edit = new Edit { Mode = load.Mode };
            var active = edit.Active == "" ? load.Active : TryNumber(edit.Active, 0, 1e9, out var activeValue) ? activeValue : (double?)null;
            var idle = edit.Idle == "" ? load.Idle : TryNumber(edit.Idle, 0, 1e9, out var idleValue) ? idleValue : (double?)null;
            GUILayout.BeginHorizontal(GUI.skin.box);
            GUILayout.BeginVertical(GUILayout.ExpandWidth(true));
            GUILayout.Label(KindLabel(load.Kind) + " · " + load.Name, wrap);
            var powers = load.Kind == Kind.Avionics ? W(active) + " активно · " + W(idle) + " во сне" :
                load.Kind == Kind.Antenna ? W(idle) + " ожидание · " + W(active) + " передача" : W(active);
            GUILayout.Label(powers, secondary);
            GUILayout.EndVertical();
            GUILayout.BeginVertical(GUILayout.Width(Mathf.Min(265, window.width * .44f)));
            var picker = area + load.Id;
            var opened = modePicker == picker;
            if (GUILayout.Button(ModeText(load.Kind, edit.Mode) + (opened ? "  ▴" : "  ▾")))
                modePicker = opened ? null : picker;
            var changed = false;
            if (opened)
            {
                var choice = GUILayout.SelectionGrid(Array.IndexOf(Modes, edit.Mode),
                    Modes.Select(mode => ModeText(load.Kind, mode)).ToArray(), 1);
                if (choice >= 0 && Modes[choice] != edit.Mode)
                {
                    edit.Mode = Modes[choice];
                    modePicker = null;
                    changed = true;
                }
            }
            if (UsesDuration(edit.Mode))
            {
                GUILayout.BeginHorizontal();
                if (edit.Mode == Schedule.Interval) changed |= Field("Старт, мин", ref edit.Start);
                changed |= Field("Длительность, мин", ref edit.Length);
                GUILayout.EndHorizontal();
                if (!TryNumber(edit.Length, 0, 1e8, out _) ||
                    (edit.Mode == Schedule.Interval && !TryNumber(edit.Start, 0, 1e8, out _)))
                    GUILayout.Label("Проверьте время интервала.", secondary);
            }
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            if (details)
            {
                if (!string.IsNullOrWhiteSpace(load.Note)) GUILayout.Label(load.Note, secondary);
                GUILayout.BeginHorizontal();
                if (load.Kind == Kind.Avionics || load.Kind == Kind.Antenna || load.Idle != 0)
                    changed |= Field("Сон / ожидание, Вт · " + W(load.Idle), ref edit.Idle, 18);
                changed |= Field("Активный режим, Вт · " + W(load.Active), ref edit.Active, 18);
                GUILayout.EndHorizontal();
                if ((edit.Active != "" && !active.HasValue) || (edit.Idle != "" && !idle.HasValue))
                    GUILayout.Label("Введите мощность от 0 Вт или очистите поле для автоматического значения.", secondary);
            }
            if (changed) { edits[load.Id] = edit; recalculate = true; }
        }

        private static string ModeText(Kind kind, Schedule mode)
        {
            if (kind == Kind.Avionics)
            {
                if (mode == Schedule.Off) return "Сон весь виток";
                if (mode == Schedule.Always) return "Активна весь виток";
                if (mode == Schedule.Light) return "Сон в тени";
            }
            if (kind == Kind.Antenna)
            {
                if (mode == Schedule.Off) return "Только ожидание";
                if (mode == Schedule.LightWindow) return "Передача на свету";
                if (mode == Schedule.ShadowWindow) return "Передача в тени";
            }
            return mode == Schedule.Off ? "Выключен" : ModeLabels[Array.IndexOf(Modes, mode)];
        }

        private void DrawComparison()
        {
            GUILayout.Label("Выберите конфигурации. Для всех действует орбита из сводки.", wrap);
            foreach (var cfg in craft.Configurations)
            {
                var was = comparison.Contains(cfg.Key);
                var value = GUILayout.Toggle(was, cfg.Title);
                if (was == value) continue;
                if (value) comparison.Add(cfg.Key);
                else comparison.Remove(cfg.Key);
                recalculate = true;
            }
            foreach (var row in compared)
            {
                GUILayout.Label(row.title, heading);
                var r = row.result;
                GUILayout.Label("Расход до " + W(r.PeakLoad) + "   •   Панели до " + W(r.PeakSolar) +
                    "   •   Мин. " + Wh(r.Minimum) + "   •   Баланс " + Wh(r.Balance) + "/виток" +
                    (r.Loss.HasValue ? "   •   Разряд через " + Duration(r.Loss.Value) : "") +
                    (r.Incomplete ? "   •   Неполные данные" : ""), wrap);
            }
        }

        private bool Selector(string label, string value, int current, int count, out int next)
        {
            next = current;
            GUILayout.BeginHorizontal();
            if (label.Length > 0) GUILayout.Label(label, GUILayout.Width(95));
            if (GUILayout.Button("‹", GUILayout.Width(27))) next = (current + count - 1) % count;
            GUILayout.Label(value, wrap, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("›", GUILayout.Width(27))) next = (current + 1) % count;
            GUILayout.EndHorizontal();
            return next != current;
        }

        private bool Field(string label, ref string value, int maxLength = 16, int width = 0)
        {
            if (width > 0) GUILayout.BeginVertical(GUILayout.Width(width));
            else GUILayout.BeginVertical();
            GUILayout.Label(label, wrap);
            var next = GUILayout.TextField(value, maxLength, GUILayout.MinWidth(44));
            GUILayout.EndVertical();
            if (next == value) return false;
            value = next;
            recalculate = true;
            return true;
        }

        private void Toggle(string label, ref bool value)
        {
            var next = GUILayout.Toggle(value, label);
            if (next != value) { value = next; recalculate = true; }
        }

        private static bool UsesDuration(Schedule mode) =>
            mode == Schedule.Interval || mode == Schedule.LightWindow || mode == Schedule.ShadowWindow;

        private static bool TryNumber(string text, double min, double max, out double value) =>
            double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            value >= min && value <= max;

        private static string F(double value) => value.ToString("0.##", Russian);
        private static string W(double? value) => value == null ? "неизвестно" : value >= 1000 ? F(value.Value / 1000) + " кВт" : F(value.Value) + " Вт";
        private static string Kj(double wattHours) => F(wattHours * 3.6) + " кДж";
        private static string Wh(double value) => Math.Abs(value) >= 1000 ? F(value / 1000) + " кВт·ч" : F(value) + " Вт·ч";
        private static string Percent(double value, double capacity) => capacity > 0 ? F(100 * value / capacity) + "%" : "0%";

        private static string Duration(double seconds)
        {
            var value = (long)Math.Max(0, Math.Min(1e15, Math.Round(seconds)));
            if (value >= 3600) return value / 3600 + " ч " + value % 3600 / 60 + " мин";
            if (value >= 60) return value / 60 + " мин " + value % 60 + " с";
            return value + " с";
        }

        private static string KindLabel(Kind kind)
        {
            switch (kind)
            {
                case Kind.Avionics: return "Авионика RP‑1";
                case Kind.Antenna: return "Антенна";
                case Kind.Experiment: return "Эксперимент";
                case Kind.Solar: return "Солнечная панель";
                case Kind.Generator: return "Источник";
                default: return "Потребитель";
            }
        }
    }
}
