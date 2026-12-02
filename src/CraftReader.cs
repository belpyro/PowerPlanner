using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using KSP.Localization;

namespace PowerPlanner
{
    internal sealed class CraftReader
    {
        internal sealed class Configuration
        {
            internal string Key, Title;
            internal Branch Branch;
        }

        internal sealed class Inventory
        {
            internal double Capacity, Stored, ProceduralAvionicsCapacity;
            internal int ProceduralBatteryCount;
            internal readonly List<Load> Loads = new List<Load>();
            internal readonly HashSet<string> Notes = new HashSet<string>();
        }

        private const string EC = "ElectricCharge";
        private const double WattsPerEcPerSecond = 1000;
        private const double WattHoursPerEc = 1 / 3.6;
        private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private readonly Type profile = Type.GetType("KERBALISM.Profile, Kerbalism", false);
        internal readonly List<Part> Parts;
        internal readonly List<Configuration> Configurations = new List<Configuration>();
        internal readonly HashSet<string> Notes = new HashSet<string>();

        internal CraftReader(ShipConstruct ship)
        {
            Parts = ship.parts.Where(p => p != null).ToList();
            var ids = Parts.Select((part, index) => new { part, index }).ToDictionary(x => x.part, x => x.index);
            var parents = Parts.Select(p => p.parent != null && ids.TryGetValue(p.parent, out var parent) ? parent : -1).ToArray();
            var events = new List<Separation>();
            for (var index = 0; index < Parts.Count; ++index)
            {
                var part = Parts[index];
                foreach (PartModule module in part.Modules)
                {
                    if (part.inverseStage < 0 || !module.stagingEnabled || !module.isEnabled) continue;
                    if (module is ModuleDecouplerBase decoupler && !decoupler.isDecoupled)
                    {
                        if (decoupler.isOmniDecoupler && module is ModuleDecouple)
                        {
                            if (parents[index] >= 0) events.Add(new Separation(part.inverseStage, index, parents[index]));
                            foreach (var child in part.children)
                                if (ids.TryGetValue(child, out var childId))
                                    events.Add(new Separation(part.inverseStage, index, childId));
                        }
                        else
                        {
                            var node = (Get(decoupler, "explosiveNode") as AttachNode) ??
                                part.FindAttachNode(decoupler.explosiveNodeID) ??
                                (part.srfAttachNode != null && part.srfAttachNode.id == decoupler.explosiveNodeID ? part.srfAttachNode : null);
                            if (node?.attachedPart != null && ids.TryGetValue(node.attachedPart, out var target))
                            {
                                if (parents[index] == target || parents[target] == index)
                                    events.Add(new Separation(part.inverseStage, index, target));
                                else Notes.Add("Связь через узел " + Title(part) + " вне основного дерева деталей.");
                            }
                        }
                    }
                    else if (module is ModuleDockingNode port && port.StagingEnabled())
                    {
                        var node = (Get(port, "referenceNode") as AttachNode) ?? part.FindAttachNode(port.referenceAttachNode);
                        if (node?.attachedPart != null && ids.TryGetValue(node.attachedPart, out var target))
                            events.Add(new Separation(part.inverseStage, index, target));
                    }
                    else if (module is LaunchClamp && parents[index] >= 0)
                        events.Add(new Separation(part.inverseStage, index, parents[index]));
                    else if (module.moduleName.IndexOf("decoupl", StringComparison.OrdinalIgnoreCase) >= 0 && !(module is ModuleDecouplerBase))
                        Notes.Add("Проверьте нестандартное отделение: " + Title(part) + " · " + module.moduleName + ".");
                }
            }

            foreach (var branch in StageGraph.AfterStages(parents, events))
            {
                var set = new HashSet<int>(branch.Parts);
                var root = branch.Parts.FirstOrDefault(i => !set.Contains(parents[i]));
                var command = branch.Parts.Where(i => Parts[i].Modules.Contains<ModuleCommand>()).DefaultIfEmpty(root).First();
                var name = branch.Stage.HasValue
                    ? "После " + branch.Stage.Value + " · " + Title(Parts[command]) + " (" + branch.Parts.Length + " дет.)"
                    : "Весь корабль (" + branch.Parts.Length + " дет.)";
                Configurations.Add(new Configuration
                {
                    Key = branch.Stage + ":" + PartKey(Parts[root], root),
                    Title = name,
                    Branch = branch
                });
            }
        }

        internal Inventory Read(Configuration configuration)
        {
            var data = new Inventory();
            foreach (var note in Notes) data.Notes.Add(note);
            var processes = StaticField(profile, "processes") as IEnumerable;
            var processList = processes?.Cast<object>().ToArray() ?? new object[0];
            foreach (var index in configuration.Branch.Parts)
            {
                var part = Parts[index];
                var modules = part.Modules.Cast<PartModule>().ToArray();
                var resource = part.Resources.Get(EC);
                if (resource != null && resource.flowState)
                {
                    data.Capacity += resource.maxAmount * WattHoursPerEc;
                    data.Stored += resource.amount * WattHoursPerEc;
                }
                if (modules.Any(m => m.moduleName == "ModuleProceduralAvionics"))
                {
                    var capacity = resource != null && resource.flowState ? resource.maxAmount * WattHoursPerEc : 0;
                    data.ProceduralAvionicsCapacity += capacity;
                    ++data.ProceduralBatteryCount;
                }
                var hasAvionics = modules.Any(m => m.isEnabled && HasAvionics(m));
                var solar = modules.Where(m => m.isEnabled && m.moduleName == "SolarPanelFixer").ToArray();
                for (var i = 0; i < modules.Length; ++i)
                {
                    var module = modules[i];
                    // Kerbalism disables the stock simulation module of supported solar panels.
                    if (!module.isEnabled) continue;
                    var id = PartKey(part, index) + ":" + i;
                    try
                    {
                        ReadModule(data, part, module, id, hasAvionics, solar.Length > 0, processList);
                    }
                    catch (Exception ex)
                    {
                        data.Loads.Add(New(id, Title(part) + " · " + module.moduleName, Kind.System, null, null,
                            Schedule.Always, "Ошибка чтения. Введите мощность вручную."));
                        UnityEngine.Debug.LogWarning("[PowerPlanner] " + module.moduleName + ": " + (ex.InnerException ?? ex).Message);
                    }
                }
            }
            if (configuration.Branch.Parts.Any(i => Parts[i].CrewCapacity > 0) && profile != null)
                data.Notes.Add("Для экипажа задайте дополнительный расход на терморегуляцию с учётом экипажа и объёма.");
            return data;
        }

        private static void ReadModule(Inventory data, Part part, PartModule module, string id,
            bool hasAvionics, bool hasFixer, object[] processes)
        {
            var title = Title(part);
            if (HasAvionics(module))
            {
                var dead = Flag(module, "dead");
                var active = dead ? 0 : Rate(Call(module, "GetEnabledkW"));
                var idle = dead ? 0 : Rate(Call(module, "GetDisabledkW"));
                var selectable = Call(module, "GetToggleable") as bool? ?? true;
                var mode = Flag(module, "systemEnabled", true) ? Schedule.Always : Schedule.Off;
                data.Loads.Add(New(id, title, Kind.Avionics, idle, active, mode,
                    selectable ? "RP‑1 · активна / сон" : "RP‑1 · сон задаётся как сценарий; проверьте, доступно ли переключение."));
                return;
            }

            switch (module.moduleName)
            {
                case "ModuleRealAntenna":
                    var antenna = Get(module, "RAAntenna");
                    var condition = Get(module, "Condition")?.ToString();
                    var enabled = condition == null || condition == "Enabled";
                    var idle = enabled ? Rate(Get(antenna, "IdlePowerDraw")) : 0;
                    var tx = enabled ? Number(Get(antenna, "PowerDrawLinear")) / 1000 : 0;
                    data.Loads.Add(New(id, title, Kind.Antenna, idle, idle + tx, Schedule.Off,
                        enabled ? "RealAntennas · ожидание / передача. Для передачи предполагается раскрытая антенна и доступная линия связи." :
                        "RealAntennas · " + condition + " в конфигурации корабля."));
                    return;
                case "Experiment":
                    var experiment = Get(module, "experiment_id") as string;
                    var name = Get(Get(module, "ExpInfo"), "Title") as string;
                    var requires = Get(module, "requires") as string;
                    var crew = Get(module, "crew_operate") as string;
                    var extra = Get(module, "resources") as string;
                    data.Loads.Add(New(id, title + " · " + (name ?? experiment ?? "эксперимент"), Kind.Experiment,
                        0, Rate(Get(module, "ec_rate")), Flag(module, "Running") ? Schedule.Always : Schedule.Off,
                        string.Join(" · ", new[] { requires, crew, extra }.Where(x => !string.IsNullOrWhiteSpace(x)))));
                    return;
                case "SolarPanelFixer":
                    if (!Flag(module, "editorEnabled", true)) return;
                    var panel = Get(module, "SolarPanel");
                    var nominal = Rate(Get(module, "nominalRate"));
                    // ROSolar sets the live rate on the selected procedural variant.
                    var ro = part.Modules.Cast<PartModule>().FirstOrDefault(m => m.moduleName == "ModuleROSolar");
                    if (ro != null) nominal = Rate(Get(ro, "currentRate")) ?? nominal;
                    var cosine = Number(Call(panel, "GetMaxCosineFactor")) ?? 1;
                    data.Loads.Add(New(id, title, Kind.Solar, 0, nominal * cosine, Schedule.Always,
                        "Номинал у Земли. Предполагается раскрытие панели."));
                    return;
                case "Laboratory":
                case "GravityRing":
                case "Greenhouse":
                case "Harvester":
                    var operation = Flag(module, "running") || Flag(module, "active") || Flag(module, "deployed");
                    data.Loads.Add(New(id, title + " · " + module.moduleName, Kind.System, 0,
                        Rate(Get(module, "ec_rate")), operation ? Schedule.Always : Schedule.Off,
                        "Kerbalism · номинальный расход."));
                    return;
                case "ProcessController":
                    var key = Get(module, "resource") as string;
                    if (string.IsNullOrEmpty(key)) return;
                    var process = processes.FirstOrDefault(p => (Get(p, "modifiers") as IList)?.Contains(key) == true);
                    var amount = Number(Get(module, "capacity"));
                    var running = Flag(module, "running", true) && !Flag(module, "broken");
                    if (process == null)
                    {
                        data.Notes.Add("Проверьте режим процесса Kerbalism: " + title + " · " + key + ".");
                        return;
                    }
                    var inputs = Get(process, "inputs") as IDictionary;
                    var outputs = Get(process, "outputs") as IDictionary;
                    var modifiers = (Get(process, "modifiers") as IEnumerable)?.Cast<object>().Select(x => x.ToString()).ToArray() ?? new string[0];
                    if (modifiers.Contains("landed") || modifiers.Contains("surface") || modifiers.Contains("breathable")) return;
                    var available = part.Resources.Get(key);
                    if (available != null) amount = available.maxAmount;
                    var processTitle = Get(module, "title") as string;
                    var note = modifiers.Contains("non_breathable") ? "Kerbalism · вакуум" : "Kerbalism · номинальная мощность";
                    if ((inputs?.Contains(EC) == true || outputs?.Contains(EC) == true) &&
                        modifiers.Any(m => m != key && m != "non_breathable"))
                        data.Notes.Add("Проверьте режим процесса Kerbalism: " + title + " · " + (processTitle ?? key) + ".");
                    if (inputs?.Contains(EC) == true)
                        data.Loads.Add(New(id + ":in", title + " · " + (processTitle ?? key), Kind.System,
                            0, Rate(inputs[EC]) * amount, running ? Schedule.Always : Schedule.Off, note));
                    if (outputs?.Contains(EC) == true)
                        data.Loads.Add(New(id + ":out", title + " · " + (processTitle ?? key), Kind.Generator,
                            0, Rate(outputs[EC]) * amount, running ? Schedule.Always : Schedule.Off,
                            note + ". Проверьте запас реагентов и срок работы."));
                    return;
            }

            if (module is ModuleDeployableSolarPanel stockPanel)
            {
                if (!hasFixer && stockPanel.resourceName == EC)
                    data.Loads.Add(New(id, title, Kind.Solar, 0, Rate(stockPanel.chargeRate), Schedule.Always,
                        "Номинал у Земли. Предполагается раскрытие панели."));
                return;
            }
            if (module is ModuleCommand && hasAvionics) return; // RP-1 owns this part's command EC line.
            if (module is ModuleDataTransmitter transmitter)
            {
                var tx = transmitter.packetInterval > 0 ? transmitter.packetResourceCost / transmitter.packetInterval : (double?)null;
                if (transmitter.GetConsumedResources().Any(r => r.name == EC))
                    data.Loads.Add(New(id, title, Kind.Antenna, 0, Rate(tx), Schedule.Off, "Штатный передатчик."));
                return;
            }
            if (module is ModuleLight light && light.useResources && light.resourceName == EC)
            {
                data.Loads.Add(New(id, title, Kind.System, 0, Rate(light.resourceAmount), Schedule.Off, "Освещение."));
                return;
            }
            var input = SignedResource(module.resHandler?.inputResources);
            var output = SignedResource(module.resHandler?.outputResources);
            var modeDefault = module is ModuleGenerator generator
                ? (generator.isAlwaysActive || generator.generatorIsActive ? Schedule.Always : Schedule.Off)
                : module is ModuleCommand ? Schedule.Always : Schedule.Off;
            var consumption = input.positive + output.negative;
            var generation = output.positive + input.negative;
            if (consumption > 0)
                data.Loads.Add(New(id + ":in", title + " · " + module.moduleName, Kind.System, 0,
                    consumption * WattsPerEcPerSecond, modeDefault, null));
            if (generation > 0)
                data.Loads.Add(New(id + ":out", title + " · " + module.moduleName, Kind.Generator, 0,
                    generation * WattsPerEcPerSecond, modeDefault, "Номинальная мощность. Проверьте запас топлива."));
            if (module is BaseConverter && generation == 0 && consumption == 0)
                data.Notes.Add("Проверьте режим и мощность конвертера: " + title + " · " + module.moduleName + ".");
        }

        private static (double positive, double negative) SignedResource(IEnumerable<ModuleResource> values)
        {
            var rates = values?.Where(r => r.name == EC).Select(r => r.rate).ToArray() ?? new double[0];
            return (rates.Where(r => r > 0).Sum(), -rates.Where(r => r < 0).Sum());
        }

        private static bool HasAvionics(PartModule module) =>
            module.moduleName == "ModuleAvionics" || module.moduleName == "ModuleProceduralAvionics";

        internal static Load New(string id, string name, Kind kind, double? idle, double? active, Schedule mode, string note)
        {
            return new Load { Id = id, Name = Localizer.Format(name), Kind = kind, Idle = idle, Active = active, Mode = mode, Note = note };
        }

        private static string Title(Part p) => p.partInfo?.title ?? p.name;
        private static string PartKey(Part p, int index) => p.persistentId == 0 ? "i" + index : "p" + p.persistentId;
        private static double? Rate(object value) => Number(value) * WattsPerEcPerSecond;
        private static double? Number(object value)
        {
            if (value == null) return null;
            var number = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
            return double.IsNaN(number) || double.IsInfinity(number) || number < 0 ? (double?)null : number;
        }

        private static bool Flag(object source, string member, bool fallback = false) => Get(source, member) as bool? ?? fallback;
        private static object StaticField(Type type, string member) =>
            type?.GetField(member, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);

        private static object Get(object source, string member)
        {
            if (source == null) return null;
            for (var type = source.GetType(); type != null; type = type.BaseType)
            {
                var field = type.GetField(member, Members | BindingFlags.DeclaredOnly);
                if (field != null) return field.GetValue(source);
                var property = type.GetProperty(member, Members | BindingFlags.DeclaredOnly);
                if (property != null) return property.GetValue(source, null);
            }
            return null;
        }

        private static object Call(object source, string name) =>
            source?.GetType().GetMethod(name, Members, null, Type.EmptyTypes, null)?.Invoke(source, null);
    }
}
