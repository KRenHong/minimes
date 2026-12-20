using System.Text.Json;

namespace MiniMes.Web.Equipment;

// One SECS/GEM-style message between the MES (the "host") and a machine. "S2F41" means stream 2
// (equipment control), function 41 (host command). An odd function is a question or a report; the
// even function after it (S2F42) is its reply.
// In real SECS-II the body is a binary tree of typed items. Here it is a JSON text, the same text
// that is stored in EquipmentMessages.Body (R8).
// LotId is null for a message that is not about a lot, such as an alarm (R14).
public record SecsMessage(int Stream, int Function, string Name, string EquipmentCode, int? LotId, string Body)
{
    // How people write it: "S2F41".
    public string Code => $"S{Stream}F{Function}";

    // R8: when the MES received this message from the machine; null for a message the MES builds.
    // The handler sets it once, and it becomes the stored row's Timestamp. So "this message is already
    // stored" can be checked after a failed save: same machine, code and receipt time. A real SECS
    // header carries "system bytes", a transaction id, for this; the receipt time needs no new column.
    // An init property, not a constructor parameter: it is set with "message with { ... }".
    public DateTime? ReceivedAtUtc { get; init; }

    // R13: the MES tells the machine to start a lot with a recipe version.
    public static SecsMessage Start(string machineCode, int lotId, string lotNumber, string recipeName, int recipeVersion)
    {
        var body = JsonSerializer.Serialize(new { lot = lotNumber, recipe = recipeName, version = recipeVersion });
        return new SecsMessage(2, 41, "Start", machineCode, lotId, body);
    }

    // R13: the machine accepts the start command.
    public static SecsMessage Accepted(SecsMessage start)
    {
        return new SecsMessage(2, 42, "Accepted", start.EquipmentCode, start.LotId, LotOnly(start));
    }

    // R13: the machine reports that the run is finished, with its measurement.
    public static SecsMessage ProcessComplete(string machineCode, int? lotId, string lotNumber, decimal measurement)
    {
        var body = JsonSerializer.Serialize(new { lot = lotNumber, measurement });
        return new SecsMessage(6, 11, "ProcessComplete", machineCode, lotId, body);
    }

    // R13: the MES confirms that it received the report.
    public static SecsMessage Acknowledged(SecsMessage report)
    {
        return new SecsMessage(6, 12, "Acknowledged", report.EquipmentCode, report.LotId, LotOnly(report));
    }

    // R14: the machine reports an alarm.
    public static SecsMessage AlarmReport(string machineCode, string alarmText)
    {
        var body = JsonSerializer.Serialize(new { alarm = alarmText });
        return new SecsMessage(5, 1, "AlarmReport", machineCode, null, body);
    }

    // R14: the MES confirms that it received the alarm.
    public static SecsMessage AlarmAcknowledged(SecsMessage alarm)
    {
        var body = JsonSerializer.Serialize(new { alarm = alarm.ReadText("alarm") });
        return new SecsMessage(5, 2, "Acknowledged", alarm.EquipmentCode, null, body);
    }

    // The methods below read one value from the body. They return null when the body is not JSON,
    // or the value is missing or of another type, because a machine can send anything.

    public string? ReadText(string property)
    {
        if (ReadValue(property) is not { } value)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }

    public decimal? ReadDecimal(string property)
    {
        if (ReadValue(property) is not { } value)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        // A number too large for a decimal is "missing" too.
        if (!value.TryGetDecimal(out var number))
        {
            return null;
        }

        return number;
    }

    public int? ReadInt(string property)
    {
        if (ReadValue(property) is not { } value)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        // 2.5 or 99999999999 is not an int.
        if (!value.TryGetInt32(out var number))
        {
            return null;
        }

        return number;
    }

    // Clone: the JsonDocument is disposed at the end of this method, and a value read from it would
    // be gone with it. Clone makes a copy that lives on its own.
    private JsonElement? ReadValue(string property)
    {
        try
        {
            using var document = JsonDocument.Parse(Body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(property, out var value))
            {
                return value.Clone();
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A reply repeats the lot of the message it answers, so the log shows it on both rows.
    private static string LotOnly(SecsMessage message)
    {
        return JsonSerializer.Serialize(new { lot = message.ReadText("lot") });
    }
}
