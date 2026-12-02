using CoolingChan.Brain;
using CoolingChan.Hardware;

namespace CoolingChan.Core;

internal sealed class Dialogue
{
    private readonly Dictionary<string, int> _previous = new();

    // Start each event at a random line, then use every line before repeating one.
    // Zero selects the original translation in Strings.
    public Decision Choose(Decision decision)
    {
        if (!Lines.TryGetValue(decision.Key, out var lines)) return decision;
        int count = lines.Length + 1;
        int index = _previous.TryGetValue(decision.Key, out int previous)
            ? (previous + 1) % count : Random.Shared.Next(count);
        _previous[decision.Key] = index;
        return decision with { Line = index };
    }

    public static string Text(Decision decision)
    {
        object[] args = decision.Args;
        if (args is [PerfMode profile]) args = [Strings.PerfName(profile)];
        if (decision.Line == 0) return Strings.T(decision.Key, args);
        var line = Lines[decision.Key][decision.Line - 1];
        return string.Format(Strings.Spanish ? line.Es : line.En, args);
    }

    private static readonly Dictionary<string, (string En, string Es)[]> Lines = new()
    {
        ["d.hello"] =
        [
            ("Your little night watch is here. First up: the thermometers.", "Llegó tu pequeña guardiana. Primero, los termómetros."),
            ("Hi from the taskbar! I saved you a seat by the gauges.", "¡Hola desde la bandeja! Te guardé un sitio junto a los indicadores."),
            ("Hair ribbon tied, thermometers ready. Hi!", "Lazo en su sitio, termómetros listos. ¡Hola!"),
            ("I'll keep an eye on the degrees. What are we doing today?", "Yo miro los grados. ¿Qué hacemos hoy?"),
            ("Is this seat taken? It's got a lovely view of the CPU.", "¿Está libre este sitio? Desde aquí se ve de maravilla la CPU."),
            ("Cooling-chan on duty. Let's see how warm it is in here.", "Cooling-chan de guardia. A ver qué temperatura hace aquí."),
        ],
        ["d.sleepy"] =
        [
            ("Zzz… one eye on the dial. Fans {2}% / {3}%.", "Zzz… tengo un ojo en el indicador. Ventiladores al {2}% / {3}%."),
            ("Hear that? Almost nothing. {2}% / {3}%. Lovely.", "¿Oyes eso? Casi nada. {2}% / {3}%. Qué gusto."),
            ("Tiny breeze, big yawn. {2}% / {3}%.", "Brisa chiquita, bostezo enorme. {2}% / {3}%."),
            ("Permission to whisper? Fans at {2}% / {3}%.", "¿Hablamos bajito? Ventiladores al {2}% / {3}%."),
            ("It's so quiet I can hear my ribbon rustle. {2}% / {3}%.", "Con este silencio oigo hasta mi lazo. {2}% / {3}%."),
            ("I'll count fan blades instead of sheep. {2}% / {3}%.", "Hoy cuento aspas en vez de ovejas. {2}% / {3}%."),
            ("If I yawn, you didn't see it. Fans {2}% / {3}%.", "Si bostezo, tú disimula. Ventiladores al {2}% / {3}%."),
        ],
        ["d.up"] =
        [
            ("A breeze for the CPU, a breeze for the GPU. {2}% / {3}%.", "Brisa para la CPU, brisa para la GPU. {2}% / {3}%."),
            ("Rolling up my sleeves. Fans to {2}% / {3}%.", "Me arremango. Ventiladores al {2}% / {3}%."),
            ("Time to put these little blades to work. {2}% / {3}%.", "Hora de poner a trabajar estas aspitas. {2}% / {3}%."),
            ("I can spare a little more wind. {2}% / {3}%.", "Tengo un poquito más de viento para ti. {2}% / {3}%."),
            ("One notch breezier. CPU {2}%, GPU {3}%.", "Un puntito más de brisa. CPU {2}%, GPU {3}%."),
            ("Wind delivery! Your order is {2}% / {3}%.", "¡Reparto de viento! Tu pedido es {2}% / {3}%."),
        ],
        ["d.down"] =
        [
            ("Easy now, blades. Let's try {2}% / {3}%.", "Despacio, aspas. Probemos al {2}% / {3}%."),
            ("Turning the volume down a little. Fans {2}% / {3}%.", "Le bajo un poco el volumen al viento. {2}% / {3}%."),
            ("A softer breeze this time. {2}% / {3}%.", "Esta vez toca una brisa suave. {2}% / {3}%."),
            ("Backing off a notch. CPU {2}%, GPU {3}%.", "Aflojo un poquito. CPU {2}%, GPU {3}%."),
            ("Shhh, little fans. {2}% / {3}% will do.", "Chist, ventiladores. Con {2}% / {3}% alcanza."),
            ("I like this part. A little less whoosh. {2}% / {3}%.", "Esta parte me gusta. Un poquito menos de fuuu. {2}% / {3}%."),
        ],
        ["d.rising"] =
        [
            ("That curve is climbing. I'll meet it at {2}% / {3}%.", "Esa curva viene en subida. La espero al {2}% / {3}%."),
            ("Up go the degrees. Quick, fans to {2}% / {3}%.", "Ahí van los grados. ¡Rápido, aspas al {2}% / {3}%!"),
            ("I see the climb. Sending air early: {2}% / {3}%.", "Ya vi la subida. Adelanto la brisa al {2}% / {3}%."),
            ("The graph is getting steep. Fans {2}% / {3}%.", "Qué empinada se puso la gráfica. Ventiladores al {2}% / {3}%."),
            ("No nap for me; temps are rising. {2}% / {3}%.", "Se acabó mi siesta, suben los grados. {2}% / {3}%."),
        ],
        ["d.hot"] =
        [
            ("It's toasty. CPU {0}°, GPU {1}°. Fans {2}% / {3}%.", "Hace calorcito. CPU {0}°, GPU {1}°. Aspas al {2}% / {3}%."),
            ("Sleeves up. CPU {0}°, GPU {1}°. Air at {2}% / {3}%.", "Mangas arriba. CPU {0}°, GPU {1}°. Aire al {2}% / {3}%."),
            ("Watching that heat. CPU {0}°, GPU {1}°. Fans {2}% / {3}%.", "Atenta al calor. CPU {0}°, GPU {1}°. Ventiladores al {2}% / {3}%."),
            ("Warm in here! CPU {0}°, GPU {1}°. I'll use {2}% / {3}%.", "¡Qué calor aquí! CPU {0}°, GPU {1}°. Pido {2}% / {3}%."),
        ],
        ["d.learnMore"] =
        [
            ("Note to self: more air for {0} at {1}°C. New mark: {2}%.", "Nota mental: más aire para {0} a {1}°C. Nueva marca: {2}%."),
            ("Little pencil, big job. {0} at {1}°C now gets {2}%.", "Lápiz en mano. Para {0} a {1}°C apunto {2}%."),
            ("Made room for more breeze: {0}, {1}°C, {2}%.", "Dejé sitio para más brisa: {0}, {1}°C, {2}%."),
            ("Underlined in my notebook: {0} at {1}°C needs {2}%.", "Subrayado en mi libreta: {0} a {1}°C pide {2}%."),
        ],
        ["d.learnLess"] =
        [
            ("A quieter setting for next time: {0}, {1}°C, {2}%.", "Algo más silencioso para la próxima: {0}, {1}°C, {2}%."),
            ("Erasing a little noise from my notes. {0}, {1}°C → {2}%.", "Borro un poquito de ruido de mis notas. {0}, {1}°C → {2}%."),
            ("{0} can whisper at {1}°C. I've pencilled in {2}%.", "{0} puede ir más suave a {1}°C. Apunto {2}%."),
            ("Found a spot to ease off: {0} at {1}°C, down to {2}%.", "Aquí puedo aflojar: {0} a {1}°C baja al {2}%."),
        ],
        ["d.maxCpu"] =
        [
            ("CPU at {0}°C. Requesting MAX cooling now.", "CPU a {0}°C. Pido refrigeración MÁXIMA ahora."),
            ("CPU alert, {0}°C! Both fans to MAX.", "¡Alerta de CPU, {0}°C! Ambos ventiladores al MÁXIMO."),
            ("Thermal alert: CPU {0}°C. Calling for MAX.", "Alerta térmica: CPU a {0}°C. Solicito MÁXIMO."),
        ],
        ["d.maxGpu"] =
        [
            ("GPU at {0}°C. Requesting MAX cooling now.", "GPU a {0}°C. Pido refrigeración MÁXIMA ahora."),
            ("GPU alert, {0}°C! Both fans to MAX.", "¡Alerta de GPU, {0}°C! Ambos ventiladores al MÁXIMO."),
            ("Thermal alert: GPU {0}°C. Calling for MAX.", "Alerta térmica: GPU a {0}°C. Solicito MÁXIMO."),
        ],
        ["d.leaveMax"] =
        [
            ("Hottest reading is {0}°C. Easing out of MAX.", "La lectura más alta es {0}°C. Salgo del MÁXIMO."),
            ("Breathing easier at {0}°C. Stepping down from MAX.", "Respiro mejor a {0}°C. Dejo el MÁXIMO."),
            ("{0}°C now. Time to give those blades a breather.", "Ya estamos a {0}°C. Las aspas pueden tomar un respiro."),
        ],
        ["d.ctlAuto"] =
        [
            ("I'll watch the gauges. The laptop gets the fan controls.", "Yo miro los indicadores. El portátil se encarga del aire."),
            ("Handing the fan dial back to the firmware.", "Le devuelvo al firmware el mando de los ventiladores."),
            ("Auto selected. I'll stay here with the thermometers.", "Auto seleccionado. Me quedo aquí con los termómetros."),
        ],
        ["d.ctlChan"] =
        [
            ("My turn at the fan dial!", "¡Me toca manejar las aspas!"),
            ("Leave me the breeze. You have the keyboard.", "Déjame el viento. El teclado es tuyo."),
            ("Scoot over, fan dial. Cooling-chan is back!", "¡Hazme sitio junto al mando, que he vuelto!"),
        ],
        ["d.ctlManual"] =
        [
            ("Your sliders, my thermometers. I'll watch the limits.", "Tú pones los porcentajes. Yo vigilo los límites."),
            ("Manual it is. I'll keep an eye on the heat.", "Nos quedamos en manual. Yo sigo atenta al calor."),
            ("You pick the breeze; I'll watch for thermal trouble.", "Tú eliges la brisa. Yo vigilo que no se caliente de más."),
        ],
        ["d.ctlMax"] =
        [
            ("MAX selected. One big gust, coming up!", "MÁXIMO seleccionado. ¡Marchando una ráfaga!"),
            ("You asked for MAX. Hold onto your ribbon!", "Pediste MÁXIMO. ¡Sujétame el lazo!"),
            ("Both fans to MAX. This part is loud!", "Ambos ventiladores al MÁXIMO. ¡Esta parte hace ruido!"),
        ],
        ["d.nitroKey"] =
        [
            ("You rang? I've got the gauges right here.", "¿Me llamaste? Aquí tengo los indicadores."),
            ("That key is my doorbell. Come on in!", "Esa tecla es mi timbre. ¡Pasa!"),
            ("Hi again! Looking for the fan controls?", "¡Hola otra vez! ¿Buscabas los controles de ventilación?"),
        ],
        ["d.nitroClosed"] =
        [
            ("NitroSense is closed. Back to our gauges.", "NitroSense cerrado. Volvemos a los indicadores."),
            ("That's NitroSense tucked away.", "Listo, NitroSense ya está cerrado."),
        ],
        ["d.perf"] =
        [
            ("Profile set to {0}. Noted in my log.", "Perfil {0} activado. Lo anoto en mi registro."),
            ("{0} selected. Got it!", "Elegiste {0}. ¡Entendido!"),
        ],
        ["d.perfExternal"] =
        [
            ("Profile change spotted: the laptop now says {0}.", "Vi un cambio de perfil: el portátil indica {0}."),
            ("A new name on the dial: {0}.", "Cambió el perfil del portátil: ahora es {0}."),
        ],
        ["d.sensorsLost"] =
        [
            ("No sensor readings. Trying to return the fans to Auto.", "Sin lecturas de sensores. Intento volver a Auto."),
            ("I can't read the temperatures. Requesting firmware control.", "No puedo leer las temperaturas. Pido control al firmware."),
        ],
        ["d.sensorsHung"] =
        [
            ("Sensor read is stuck. Fan state unconfirmed.", "La lectura está bloqueada. Estado de ventiladores sin confirmar."),
            ("Still waiting on the sensors. I can't confirm fan control.", "Los sensores siguen sin responder. No puedo confirmar el control."),
        ],
        ["d.autoSafe"] =
        [
            ("Auto confirmed. The firmware has the fans while I wait.", "Auto confirmado. El firmware controla las aspas mientras espero."),
            ("The laptop has fan control. Waiting for sensor readings.", "El portátil controla los ventiladores. Espero lecturas de sensores."),
        ],
        ["d.sensorsBack"] =
        [
            ("Readings are back! I can see the temperatures again.", "¡Ya hay lecturas! Vuelvo a ver las temperaturas."),
            ("There you are, sensors. Readings are coming through.", "Ahí están mis sensores. Ya recibo sus lecturas."),
        ],
        ["d.startupPartial"] =
        [
            ("Only part of the startup change worked. Try the switch again.", "El inicio cambió solo en parte. Vuelve a probar el interruptor."),
            ("Windows startup setup is incomplete. Try toggling it again.", "El ajuste de inicio quedó incompleto. Prueba el interruptor de nuevo."),
        ],
    };
}
