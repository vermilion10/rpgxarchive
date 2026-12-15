using System.Text.Json;
using System.Text.Json.Serialization;

namespace RpgxArchive.Core.Client;

public sealed class TableField
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("row")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Row { get; set; }

    [JsonPropertyName("columns")]
    public List<string> Columns { get; set; } = [];
}

public sealed class TableDefinition
{
    [JsonPropertyName("class")]
    public string Class { get; set; } = "";

    [JsonPropertyName("fields")]
    public List<TableField> Fields { get; set; } = [];
}

public sealed class TableSchema
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    [JsonPropertyName("tables")]
    public Dictionary<string, TableDefinition> Tables { get; set; } = [];

    public static string PathIn(Workspace workspace) => Path.Combine(workspace.ClientRoot, "table-schema.json");

    public static TableSchema Build(Il2CppMetadata metadata, IEnumerable<string> tableNames)
    {
        var schema = new TableSchema();

        foreach (var table in tableNames)
        {
            var className = table + "Table";
            var type = metadata.FindTopLevelTypes(className)
                .FirstOrDefault(t => metadata.FieldNames(t).Count > 0, -1);
            if (type < 0)
            {
                continue;
            }

            var nestedByName = metadata.NestedTypes(type)
                .GroupBy(metadata.TypeName)
                .ToDictionary(g => g.Key, g => g.First());

            var definition = new TableDefinition { Class = className };
            foreach (var fieldName in metadata.FieldNames(type))
            {
                var field = new TableField { Name = fieldName };
                var row = RowTypeFor(fieldName, nestedByName);
                if (row is { } rowType)
                {
                    field.Row = metadata.TypeName(rowType);
                    var param = metadata.NestedTypes(rowType).FirstOrDefault(n => metadata.TypeName(n) == "Param", -1);
                    field.Columns = [.. metadata.FieldNames(param >= 0 ? param : rowType)];
                }

                definition.Fields.Add(field);
            }

            schema.Tables[table] = definition;
        }

        return schema;
    }

    public static TableSchema Load(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<TableSchema>(stream) ?? new TableSchema();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    private static int? RowTypeFor(string fieldName, Dictionary<string, int> nestedByName)
    {
        if (nestedByName.TryGetValue(fieldName, out var exact))
        {
            return exact;
        }

        if (fieldName.EndsWith('s') && nestedByName.TryGetValue(fieldName[..^1], out var singular))
        {
            return singular;
        }

        return null;
    }
}
