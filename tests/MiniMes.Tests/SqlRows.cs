using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace MiniMes.Tests;

// Reads the test database with plain SQL, not through EF Core, so an MCP answer can be compared
// with what is really stored. Every row becomes one text line "a | b | c" with fixed formats, so two
// lists can be compared with one Assert.Equal.
public static class SqlRows
{
    public static async Task<List<string>> ReadAsync(MesTestDatabase database, string sql)
    {
        string connectionString;
        await using (var db = database.CreateContext())
        {
            connectionString = db.Database.GetConnectionString()
                ?? throw new InvalidOperationException("The test database has no connection string.");
        }

        var rows = new List<string>();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var values = new List<string>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                values.Add(Text(reader.IsDBNull(i) ? null : reader.GetValue(i)));
            }

            rows.Add(string.Join(" | ", values));
        }

        return rows;
    }

    // One value as text. A DateTime from SQL Server is UTC (CLAUDE.md), so it is written as UTC.
    // Decimals lose their trailing zeros, so 1030.0000 (SQL) and 1030 (JSON) are equal.
    public static string Text(object? value)
    {
        return value switch
        {
            null => "null",
            DateTime time => DateTime.SpecifyKind(time, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset time => time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            decimal number => number.ToString("0.##########", CultureInfo.InvariantCulture),
            double number => ((decimal)number).ToString("0.##########", CultureInfo.InvariantCulture),
            bool flag => flag ? "1" : "0",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "null"
        };
    }

    // One JSON value of an MCP answer, written like Text writes the SQL value. A time must be local
    // time with the local offset (MCP times, Task 07); it is then written as UTC for the comparison.
    public static string Json(JsonElement element, string property)
    {
        var value = element.GetProperty(property);
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                return "null";
            case JsonValueKind.Number:
                return Text(value.GetDecimal());
            case JsonValueKind.True:
                return "1";
            case JsonValueKind.False:
                return "0";
            case JsonValueKind.String when value.TryGetDateTimeOffset(out var time) && (value.GetString() ?? "").Contains('T'):
                AssertLocalTime(value);
                return Text(time);
            default:
                return value.GetString() ?? "null";
        }
    }

    // MCP times: local time with an explicit offset (e.g. +08:00), and that offset is the local one
    // at that moment.
    public static void AssertLocalTime(JsonElement value)
    {
        var text = value.GetString() ?? "";
        Assert.Matches(@"[+-]\d\d:\d\d$", text);
        var time = value.GetDateTimeOffset();
        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(time.UtcDateTime), time.Offset);
    }

    public static string Line(JsonElement element, params string[] properties)
    {
        return string.Join(" | ", properties.Select(p => Json(element, p)));
    }
}
