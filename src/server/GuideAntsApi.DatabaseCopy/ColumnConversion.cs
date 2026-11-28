using System.Text.Json;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace GuideAntsApi.DatabaseCopy;

/// <summary>
/// One column's value path: SQL Server provider value → SQL Server converter → model value → Postgres converter →
/// Postgres provider value, with the copy's own text repair and integer coercion, reporting each on-purpose change.
/// </summary>
public sealed class ColumnConversion
{
    private readonly ValueConverter? _sqlServerConverter;
    private readonly ValueConverter? _postgresConverter;
    private readonly string _postgresStoreType;
    private readonly bool _sqlServerValueIsVectorJson;

    public ColumnConversion(
        ValueConverter? sqlServerConverter,
        ValueConverter? postgresConverter,
        string postgresStoreType,
        bool sqlServerValueIsVectorJson)
    {
        _sqlServerConverter = sqlServerConverter;
        _postgresConverter = postgresConverter;
        _postgresStoreType = postgresStoreType;
        _sqlServerValueIsVectorJson = sqlServerValueIsVectorJson;
    }

    public object? ToPostgres(object? sqlServerValue, Action<ChangeKind>? onChange)
    {
        if (sqlServerValue is null or DBNull)
        {
            return null;
        }

        // A vector arrives as float[] (read natively from SQL Server) or, in tests, as JSON text.
        object model = _sqlServerValueIsVectorJson
            ? sqlServerValue as float[] ?? JsonSerializer.Deserialize<float[]>((string)sqlServerValue)!
            : _sqlServerConverter?.ConvertFromProvider(sqlServerValue) ?? sqlServerValue;

        switch (model)
        {
            case DateTime date when date != DateTime.MaxValue && date.Ticks % TimeSpan.TicksPerMicrosecond != 0:
                onChange?.Invoke(ChangeKind.DateCutToMicroseconds);
                break;
            case string text:
                if (TextRepair.HasNul(text)) onChange?.Invoke(ChangeKind.NulReplaced);
                if (TextRepair.HasLoneSurrogate(text)) onChange?.Invoke(ChangeKind.LoneSurrogateReplaced);
                break;
        }

        var provider = _postgresConverter?.ConvertToProvider(model) ?? model;
        if (provider is string s)
        {
            provider = TextRepair.Repair(s);
        }

        return Coerce(provider);
    }

    private object Coerce(object value)
    {
        var storeType = _postgresStoreType.Split('(')[0].Trim().ToLowerInvariant();
        return storeType switch
        {
            "smallint" when value is not short => Convert.ToInt16(value),
            "integer" when value is not int => Convert.ToInt32(value),
            "bigint" when value is not long => Convert.ToInt64(value),
            _ => value,
        };
    }
}
