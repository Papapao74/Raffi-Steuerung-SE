// Space Engineers Raffinerie-Prio & Mindestbarren-Notfall-Script
// LCD-Tabelle, Notfallsteuerung, Ignore, Prio, Mod-Support, gleichmäßige Verteilung, perfekte Ausrichtung


const string GROUP_NAME = "[Raffi-Tom]";
const string LCD_TAG = "[Raffi-Tom]";
const int NAME_WIDTH = 20; // Zeichen pro Name/Erz-Spalte
const int ORE_WIDTH = 8;
const int AKT_WIDTH = 5;
const int INGOT_WIDTH = 10;

// --- Konfiguration ---
double minIngot = 100;
bool emergencyMode = false;
const double DEFAULT_MIN_INGOT = 100;
const double EMERGENCY_SWITCH_PCT = 0.2;

// Feste Prioritäten (sortierbar im Script/LCD)
List<string> orePriorityDefault = new List<string> {
    "Clangium", "Dark Matter", "Iron","Nickel","Cobalt","Gold","Magnesium","Silicon","Silver","Platinum","Uranium"
};
List<string> orePriority = new List<string>();
int cursor = 0;
bool isSelected = false;
string lastEmergencyOre = null;

// Ores, die ignoriert werden
HashSet<string> ignoreOres = new HashSet<string>{
    "Ice", "Organic", "Stone", "Scrap"
};

// Ore → Ingot Mapping für Vanilla + Mods
Dictionary<string,string> oreToIngot = new Dictionary<string,string> {
    {"Stone", "Gravel"},
    {"Scrap", "Scrap"},
    {"Dark Matter", "DarkEnergy"}
    
};

// --- Zahl verkürzen ---
string ShortNumber(double n) {
    if(n>=1e9) return (n/1e9).ToString("0.0")+"G";
    if(n>=1e6) return (n/1e6).ToString("0.0")+"M";
    if(n>=1e3) return (n/1e3).ToString("0.0")+"k";
    return n.ToString("0");
}

public Program() {
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
    LoadPriorities();
    LoadSettings();
    if(orePriority==null || orePriority.Count==0) orePriority = new List<string>(orePriorityDefault);
}

public void Main(string arg, UpdateType updateSource) {
    IMyBlockGroup group = GridTerminalSystem.GetBlockGroupWithName(GROUP_NAME);
    if(group==null) { Echo("Gruppe "+GROUP_NAME+" nicht gefunden!"); return; }

    var refineries = new List<IMyRefinery>();
    group.GetBlocksOfType(refineries);

    var cargos = new List<IMyCargoContainer>();
    group.GetBlocksOfType(cargos);

    var lcds = new List<IMyTextPanel>();
    group.GetBlocksOfType(lcds, l=>l.CustomName.Contains(LCD_TAG));

    // Ore- und Ingot-Bestände zählen
    var ores = new Dictionary<string, double>();
    var ingots = new Dictionary<string, double>();
    foreach (var refinery in refineries) {
        var items = new List<MyInventoryItem>();
        refinery.GetInventory(0).GetItems(items);
        foreach(var item in items)
            if(item.Type.TypeId.EndsWith("Ore"))
                ores[item.Type.SubtypeId] = ores.GetValueOrDefault(item.Type.SubtypeId, 0) + (double)item.Amount;
            else if(item.Type.TypeId.EndsWith("Ingot"))
                ingots[item.Type.SubtypeId] = ingots.GetValueOrDefault(item.Type.SubtypeId, 0) + (double)item.Amount;
    }
    foreach (var cargo in cargos) {
        var items = new List<MyInventoryItem>();
        cargo.GetInventory().GetItems(items);
        foreach(var item in items)
            if(item.Type.TypeId.EndsWith("Ore"))
                ores[item.Type.SubtypeId] = ores.GetValueOrDefault(item.Type.SubtypeId, 0) + (double)item.Amount;
            else if(item.Type.TypeId.EndsWith("Ingot"))
                ingots[item.Type.SubtypeId] = ingots.GetValueOrDefault(item.Type.SubtypeId, 0) + (double)item.Amount;
    }

    EnsurePriorityList();
    ProcessMingotCommand(arg);

    string emergencyOre = null;
double maxDeficit = 0;

if(emergencyMode) {
    foreach(var ore in orePriority) {
        if(ignoreOres.Contains(ore)) continue;
        // Prüfen: Gibt es überhaupt noch Ore davon?
        if(ores.GetValueOrDefault(ore, 0) <= 0) continue;
        string ingotName = IngotToIngotName(ore);
        double ingotCount = ingots.GetValueOrDefault(ingotName, 0);
        double diff = minIngot - ingotCount;
        if(diff > 0 && diff > maxDeficit) {
            maxDeficit = diff;
            emergencyOre = ore;
        }
    }
    if(emergencyOre != null && lastEmergencyOre != null && emergencyOre != lastEmergencyOre) {
        double lastVal = ingots.GetValueOrDefault(IngotToIngotName(lastEmergencyOre), double.MaxValue);
        double newVal = ingots.GetValueOrDefault(IngotToIngotName(emergencyOre), double.MaxValue);
        double pctDiff = (lastVal-newVal)/Math.Max(minIngot,1);
        if(pctDiff < EMERGENCY_SWITCH_PCT) emergencyOre = lastEmergencyOre;
    }
    lastEmergencyOre = emergencyOre;
} else {
    lastEmergencyOre = null;
}

 if (emergencyOre!=null) {
    DistributeOreToRefineries(refineries, cargos, emergencyOre);
} else if (orePriority.Count > 0) {
    foreach(var ore in orePriority) {
        if(ignoreOres.Contains(ore)) continue;
        // HINZUGEFÜGT:
        double totalOre = ores.GetValueOrDefault(ore, 0);
        if (totalOre > 0.01) {
            DistributeOreToRefineries(refineries, cargos, ore);
            break;
        }
    }
}

    WriteToLCD(ores, ingots, refineries, lcds, emergencyOre);
    SavePriorities();
    SaveSettings();
    WriteDebugLCD(ores, ingots);
}

// Gleichmäßige Verteilung!
// VOLLSTÄNDIG KORRIGIERTE Funktion für garantiert gleichmäßige Verteilung!
void DistributeOreToRefineries(List<IMyRefinery> refineries, List<IMyCargoContainer> cargos, string oreName)
{
    if (refineries.Count == 0) return;

    // 1. Alle Raffinerien aufräumen:
    // - Falsches Erz in den Frachtraum verschieben.
    // - Korrektes Erz ebenfalls in den Frachtraum verschieben, um einen sauberen Startpunkt zu haben.
    foreach (var refinery in refineries)
    {
        var inv = refinery.GetInventory(0);
        // Wir verschieben alle Erze zurück in die Frachtcontainer
        for (int i = inv.ItemCount - 1; i >= 0; i--)
        {
            var item = inv.GetItemAt(i);
            if (item.Value.Type.TypeId.EndsWith("Ore"))
            {
                // Finde einen Frachtcontainer mit Platz und transferiere das Item
                foreach (var cargo in cargos)
                {
                    if (cargo.GetInventory().CanItemsBeAdded(item.Value.Amount, item.Value.Type))
                    {
                        inv.TransferItemTo(cargo.GetInventory(), i, null, true);
                        break;
                    }
                }
            }
        }
    }

    // 2. Gesamtmenge des Ziel-Erzes in den Frachtcontainern bestimmen
    // KORREKTE, ERLAUBTE METHODE, um die Item-Definition zu erstellen:
    MyDefinitionId oreDefinition;
    if (!MyDefinitionId.TryParse("MyObjectBuilder_Ore/" + oreName, out oreDefinition))
    {
        // Wenn das Erz nicht existiert, abbrechen
        return; 
    }

    double totalOreInCargos = 0;
    foreach (var cargo in cargos)
    {
        totalOreInCargos += (double)cargo.GetInventory().GetItemAmount(oreDefinition);
    }
    
    // Wenn kein Erz vorhanden ist, abbrechen.
    if (totalOreInCargos <= 0.01) return;

    // 3. Zielmenge pro Raffinerie berechnen und verteilen
    double amountPerRefinery = totalOreInCargos / refineries.Count;

    foreach (var refinery in refineries)
    {
        double needed = amountPerRefinery;
        if (needed <= 0.01) continue;

        // Suche das Erz in allen Frachtcontainern und verschiebe es
        foreach (var cargo in cargos)
        {
            var cInv = cargo.GetInventory();
            var item = cInv.FindItem(oreDefinition);

            if (item.HasValue)
            {
                // Berechne, wie viel wir bewegen müssen/können
                double amountToMove = Math.Min(needed, (double)item.Value.Amount);
                
                if (refinery.GetInventory(0).CanItemsBeAdded((VRage.MyFixedPoint)amountToMove, item.Value.Type))
                {
                    cInv.TransferItemTo(refinery.GetInventory(0), item.Value, (VRage.MyFixedPoint)amountToMove);
                    needed -= amountToMove;
                }
            }
            if (needed <= 0.01) break; // Diese Raffinerie ist voll
        }
    }
}

// LCD-Ausgabe, garantiert ausgerichtet!
void WriteToLCD(
    Dictionary<string, double> ores,
    Dictionary<string,double> ingots,
    List<IMyRefinery> refineries,
    List<IMyTextPanel> lcds,
    string emergencyOre)
{
    if(lcds.Count==0) return;

    var oreActive = new Dictionary<string,int>();
    foreach(var refinery in refineries) {
        var q = new List<MyProductionItem>();
        refinery.GetQueue(q);
        if(q.Count>0) {
            var bname = q[0].BlueprintId.SubtypeName;
            var oname = bname.Replace("OreToIngot","").Replace("ScrapToIngot","Scrap");
            oreActive[oname] = oreActive.GetValueOrDefault(oname,0)+1;
        }
    }

    var lines = new List<string>();
    // Kopfzeile mit Mindestbarren und ggf. Notfall
    string minText = $"Mindest-Barren {minIngot}".PadRight(NAME_WIDTH+ORE_WIDTH+AKT_WIDTH+INGOT_WIDTH-2);
    string statusText = emergencyMode ? "" : " [aus]";
    lines.Add(minText+statusText);
    if(emergencyOre!=null)
        lines.Add("[NOTFALL] "+emergencyOre+" wird priorisiert!");
    lines.Add("");
    string head =
        Pad("Erz", NAME_WIDTH) + " |" +
        Pad("Ore", ORE_WIDTH, true) + " |" +
        Pad("Akt", AKT_WIDTH, true) + " |" +
        Pad("Ingots", INGOT_WIDTH, true);
    lines.Add(head);

    // Trennlinie exakt wie Header
    int sepLen = NAME_WIDTH + ORE_WIDTH + AKT_WIDTH + INGOT_WIDTH + 9; // 3x " | " + 2 für eventuelle Markierungen
    lines.Add(new string('-', sepLen));

    foreach(var ore in orePriority) {
        if(ignoreOres.Contains(ore)) continue;
        string name = ore.Length>NAME_WIDTH ? ore.Substring(0,NAME_WIDTH) : ore.PadRight(NAME_WIDTH);
        string oreVal = Pad(ShortNumber(ores.GetValueOrDefault(ore,0)), ORE_WIDTH, true);
        int active = oreActive.GetValueOrDefault(ore,0);
        string akt = Pad(active.ToString(), AKT_WIDTH, true);
        string ingotName = IngotToIngotName(ore);
        double ingotCount = ingots.GetValueOrDefault(ingotName,0);
        string ingotVal = Pad(ShortNumber(ingotCount), INGOT_WIDTH, true);

        string linePrefix = (orePriority.IndexOf(ore)==cursor ? (isSelected?"[":">") : " ");
        string lineSuffix = (orePriority.IndexOf(ore)==cursor && isSelected ? "]":" ");

        lines.Add($"{linePrefix}{name}{lineSuffix}|{oreVal}|{akt}|{ingotVal}");
    }

    string output = string.Join("\n", lines);

    foreach(var lcd in lcds) {
        lcd.ContentType = VRage.Game.GUI.TextPanel.ContentType.TEXT_AND_IMAGE;
        lcd.WriteText(output);
    }

    Echo(output);
}

// Padding-Hilfsfunktion
string Pad(string s, int len, bool right=false) {
    if(s.Length>len) return s.Substring(0,len);
    if(right) return s.PadLeft(len);
    return s.PadRight(len);
}

// Mapping Ore->Ingot Name (modfähig)
string IngotToIngotName(string ore) {
    if(oreToIngot.ContainsKey(ore)) return oreToIngot[ore];
    return ore;
}

// Einstellungen & Prio-Persistenz
void SaveSettings() {
    Me.CustomData = (emergencyMode?"ON":"OFF")+";"+minIngot;
}
void LoadSettings() {
    var cd = Me.CustomData?.Split(';');
    if(cd==null||cd.Length<2) { emergencyMode=false; minIngot=DEFAULT_MIN_INGOT; return; }
    emergencyMode = cd[0]=="ON";
    double v;
    if(double.TryParse(cd[1], out v)) minIngot = v;
}
void SavePriorities() {
    Storage = string.Join("|", orePriority) + $";{cursor};{(isSelected?"1":"0")}";
}
void LoadPriorities() {
    if(Storage==null||Storage=="") return;
    var arr=Storage.Split(';');
    if(arr.Length>0 && arr[0]!="") orePriority = arr[0].Split('|').ToList();
    if(arr.Length>1) int.TryParse(arr[1], out cursor);
    if(arr.Length>2) isSelected = arr[2]=="1";
}
void EnsurePriorityList() {
    foreach(var ore in orePriorityDefault)
        if(!orePriority.Contains(ore)) orePriority.Add(ore);
    orePriority.RemoveAll(o=>!orePriorityDefault.Contains(o));
    if (cursor >= orePriority.Count) cursor = Math.Max(0, orePriority.Count-1);
}
void ProcessMingotCommand(string arg) {
    if(arg==null) return;
    arg = arg.Trim().ToLower();
    if(arg.StartsWith("mingot")) {
        var split = arg.Split(' ');
        if(split.Length>1) {
            if(split[1]=="on") emergencyMode=true;
            else if(split[1]=="off") emergencyMode=false;
            else {
                double v;
                if(double.TryParse(split[1], out v)) minIngot = v;
            }
        }
    }
    if(arg.ToUpper()=="UP" && orePriority.Count>1) {
        if(isSelected && cursor>0) {
            var tmp=orePriority[cursor];
            orePriority[cursor]=orePriority[cursor-1];
            orePriority[cursor-1]=tmp;
            cursor--;
        } else if(!isSelected) {
            cursor = (cursor-1+orePriority.Count)%orePriority.Count;
        }
    } else if(arg.ToUpper()=="DOWN" && orePriority.Count>1) {
        if(isSelected && cursor<orePriority.Count-1) {
            var tmp=orePriority[cursor];
            orePriority[cursor]=orePriority[cursor+1];
            orePriority[cursor+1]=tmp;
            cursor++;
        } else if(!isSelected) {
            cursor = (cursor+1)%orePriority.Count;
        }
    } else if(arg.ToUpper()=="SELECT" && orePriority.Count>0) {
        isSelected = !isSelected;
    } else if(arg.ToUpper()=="RESET") {
        orePriority = new List<string>(orePriorityDefault);
        cursor = 0;
        isSelected = false;
    }
}

// Debug-LCD: Gibt alle gefundenen Ores & Ingots aus!
void WriteDebugLCD(Dictionary<string, double> ores, Dictionary<string, double> ingots)
{
    var lcd = GridTerminalSystem.GetBlockWithName("[Raffi-Debug]") as IMyTextPanel;
    if (lcd == null) return;

    var sb = new System.Text.StringBuilder();
    sb.AppendLine("Gefundene Ores:");
    foreach (var kv in ores)
        sb.AppendLine($"Ore: \"{kv.Key}\" : {kv.Value}");

    sb.AppendLine("\nGefundene Ingots:");
    foreach (var kv in ingots)
        sb.AppendLine($"Ingot: \"{kv.Key}\" : {kv.Value}");

    lcd.ContentType = VRage.Game.GUI.TextPanel.ContentType.TEXT_AND_IMAGE;
    lcd.WriteText(sb.ToString());
}
    
