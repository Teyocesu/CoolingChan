using System.Globalization;

namespace CoolingChan.Core;

/// <summary>Tiny two-language string table (English / Spanish).</summary>
public static class Strings
{
    public static bool Spanish { get; private set; }

    public static void Init(string language) =>
        Spanish = language switch
        {
            "es" => true,
            "en" => false,
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es",
        };

    public static string T(string key, params object[] args)
    {
        if (!Table.TryGetValue(key, out var pair)) return key;
        string s = Spanish ? pair.Es : pair.En;
        return args.Length == 0 ? s : string.Format(s, args);
    }

    public static string PerfName(CoolingChan.Hardware.PerfMode m) => T("perf." + m.ToString().ToLowerInvariant());

    private static readonly Dictionary<string, (string En, string Es)> Table = new()
    {
        ["d.nitroKey"] = ("You called? (NitroSense key)", "¿Me llamabas? (tecla NitroSense)"),
        ["ui.closeNitro"] = ("Close it", "Cerrarlo"),
        ["d.nitroClosed"] = ("NitroSense closed. The fans are all mine now~", "NitroSense cerrado. Ahora los ventiladores son míos~"),
        ["ui.nitroKey"] = ("NitroSense key opens Cooling-chan", "Tecla NitroSense abre Cooling-chan"),
        ["ui.perf"] = ("Laptop mode", "Modo del portátil"),
        ["perf.eco"] = ("Eco", "Eco"),
        ["perf.quiet"] = ("Quiet", "Silencioso"),
        ["perf.balanced"] = ("Balanced", "Equilibrado"),
        ["perf.performance"] = ("Performance", "Rendimiento"),
        ["perf.turbo"] = ("Turbo", "Turbo"),
        ["d.perf"] = ("{0} mode on.", "Modo {0} activado."),
        ["d.perfExternal"] = ("The laptop switched to {0} mode.", "El portátil cambió a modo {0}."),
        // ---- UI ------------------------------------------------------------------
        ["app.title"] = ("Cooling-chan", "Cooling-chan"),
        ["ui.cpu"] = ("CPU", "CPU"),
        ["ui.gpu"] = ("GPU", "GPU"),
        ["ui.system"] = ("System", "Sistema"),
        ["ui.load"] = ("Load", "Carga"),
        ["ui.fans"] = ("Fans", "Ventiladores"),
        ["ui.control"] = ("Who's in control", "Quién controla"),
        ["ui.ctl.chan"] = ("Cooling-chan", "Cooling-chan"),
        ["ui.ctl.auto"] = ("Auto", "Auto"),
        ["ui.ctl.max"] = ("Max", "Máx"),
        ["ui.ctl.manual"] = ("Manual", "Manual"),
        ["ui.personality"] = ("Personality", "Personalidad"),
        ["ui.p.silent"] = ("Quiet", "Silenciosa"),
        ["ui.p.balanced"] = ("Balanced", "Equilibrada"),
        ["ui.p.chill"] = ("Chill", "Fresquita"),
        ["ui.history"] = ("Last 10 minutes", "Últimos 10 minutos"),
        ["ui.log"] = ("What she decided", "Lo que decidió"),
        ["ui.brain"] = ("Learned {0} lessons in {1:0.0} h · hottest seen CPU {2}° / GPU {3}°",
                        "Aprendió {0} lecciones en {1:0.0} h · máximo visto CPU {2}° / GPU {3}°"),
        ["ui.settings"] = ("Settings", "Ajustes"),
        ["ui.strip"] = ("Mini bar above the taskbar", "Mini barra sobre la barra de tareas"),
        ["ui.trayTemps"] = ("Temperatures in the tray", "Temperaturas junto al reloj"),
        ["ui.bubbles"] = ("Show her speech bubbles", "Mostrar sus globitos"),
        ["ui.startup"] = ("Start with Windows", "Iniciar con Windows"),
        ["ui.language"] = ("Language: English", "Idioma: Español"),
        ["ui.resetBrain"] = ("Forget what she learned", "Olvidar lo aprendido"),
        ["ui.resetAsk"] = ("Reset Cooling-chan's learned fan curves?", "¿Borrar las curvas que aprendió Cooling-chan?"),
        ["ui.open"] = ("Open Cooling-chan", "Abrir Cooling-chan"),
        ["ui.exit"] = ("Exit (fans back to Auto)", "Salir (ventiladores en Auto)"),
        ["ui.demo"] = ("DEMO MODE · simulated sensors", "MODO DEMO · sensores simulados"),
        ["ui.curve"] = ("Learned curve", "Curva aprendida"),
        ["ui.nitroWarn"] = ("NitroSense is open and may override the fans", "NitroSense abierto: puede pisar los ventiladores"),
        ["err.title"] = ("Cooling-chan can't reach the fans", "Cooling-chan no llega a los ventiladores"),
        ["err.body"] = ("The Acer gaming WMI interface did not answer:\n{0}\n\nStart in demo mode instead?",
                        "La interfaz WMI de Acer no respondió:\n{0}\n\n¿Iniciar en modo demo?"),

        // ---- Cooling-chan speaking -------------------------------------------------
        ["d.hello"] = ("Hi! I'm watching your temperatures now~", "¡Hola! Ya estoy vigilando tus temperaturas~"),
        ["d.maxCpu"] = ("CPU hit {0}°C! Fans to MAX!", "¡CPU a {0}°C! ¡Ventiladores al MÁXIMO!"),
        ["d.maxGpu"] = ("GPU hit {0}°C! Fans to MAX!", "¡GPU a {0}°C! ¡Ventiladores al MÁXIMO!"),
        ["d.leaveMax"] = ("Phew… down to {0}°C. Easing off the max.", "Uff… ya bajó a {0}°C. Suelto el máximo."),
        ["d.hot"] = ("It's getting hot (CPU {0}° / GPU {1}°). Fans {2}% / {3}%.",
                     "Se está calentando (CPU {0}° / GPU {1}°). Ventiladores {2}% / {3}%."),
        ["d.rising"] = ("Temps are climbing fast, getting ahead: {2}% / {3}%.",
                        "Las temperaturas suben rápido, me adelanto: {2}% / {3}%."),
        ["d.up"] = ("A bit more air: {2}% / {3}%.", "Un poco más de aire: {2}% / {3}%."),
        ["d.down"] = ("All calm, slowing fans to {2}% / {3}%.", "Todo tranquilo, bajo a {2}% / {3}%."),
        ["d.sleepy"] = ("Nothing to do… quiet fans ({2}% / {3}%). Zzz", "Nada que hacer… ventiladores suaves ({2}% / {3}%). Zzz"),
        ["d.learnMore"] = ("Noted: the {0} needs more air around {1}°C → {2}%.",
                           "Anotado: la {0} necesita más aire cerca de {1}°C → {2}%."),
        ["d.learnLess"] = ("Noted: the {0} is fine with less around {1}°C → {2}%.",
                           "Anotado: la {0} va bien con menos cerca de {1}°C → {2}%."),
        ["d.ctlAuto"] = ("OK, the laptop drives the fans now.", "Vale, ahora el portátil maneja los ventiladores."),
        ["d.ctlMax"] = ("Full power, as you wish!", "¡A toda potencia, como quieras!"),
        ["d.ctlManual"] = ("Manual mode. I'll just watch.", "Modo manual. Yo solo miro."),
        ["d.ctlChan"] = ("Leave it to me!", "¡Déjamelo a mí!"),
        ["d.sensorsLost"] = ("I lost the sensors… trying to hand the fans to the laptop.", "Perdí los sensores… intento devolver los ventiladores al portátil."),
        ["d.autoSafe"] = ("Fans on Auto (firmware) until the sensors are back.", "Ventiladores en Auto (firmware) hasta que vuelvan los sensores."),
        ["d.sensorsBack"] = ("Sensors are back! Taking over again.", "¡Volvieron los sensores! Retomo el control."),
        ["d.startupPartial"] = ("Windows startup only changed partly. Try the switch again.", "El inicio con Windows cambió solo en parte. Prueba el interruptor otra vez."),
        ["ui.noData"] = ("no data", "sin datos"),
        ["ui.unconfirmed"] = ("unconfirmed", "sin confirmar"),
        ["d.sensorsHung"] = ("The sensors stopped answering… I can't confirm the fans right now.", "Los sensores no responden… ahora no puedo confirmar los ventiladores."),
    };
}
