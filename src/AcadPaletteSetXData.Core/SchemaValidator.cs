using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace AcadPaletteSetXData.Core;

public enum SchemaIssueSeverity { Error, Warning }

public enum SchemaIssueCode
{
    InvalidJson,
    InvalidFieldType,
    FieldNameCase,
    UnsupportedFormat,
    UnsupportedVersion,
    Required,
    InvalidId,
    ReservedId,
    DuplicateId,
    UnknownType,
    UnknownReference,
    DuplicateReference,
    NotApplicable,
    InvalidDefault,
    InvalidEditor,
    InvalidFormat,
    CyclicFormat,
    InvalidColumn,
    InvalidValue,
    /// <summary>Schema records in the drawing (NOD) are damaged, incomplete or of a newer storage format.</summary>
    InvalidStorage
}

/// <summary>One problem as «объект — поле — причина» (TZXDATA 4.5).</summary>
public sealed class SchemaIssue
{
    public const string SchemaObject = "Схема";

    public SchemaIssue(SchemaIssueCode code, string objectPath, string field, string message, SchemaIssueSeverity severity = SchemaIssueSeverity.Error)
    {
        Code = code; Object = objectPath; Field = field; Message = message; Severity = severity;
    }
    public SchemaIssueCode Code { get; }
    public SchemaIssueSeverity Severity { get; }
    public string Object { get; }
    public string Field { get; }
    public string Message { get; }

    public override string ToString() =>
        (Severity == SchemaIssueSeverity.Warning ? "Предупреждение: " : "") + Object + " — " + (Field.Length == 0 ? "—" : Field) + " — " + Message;
}

/// <summary>
/// Schema checks shared by JSON import, NOD and the schema editor (TZXDATA 4.5). A schema with
/// errors must not be written to NOD; warnings (unknown types, inapplicable fields) do not block it.
/// </summary>
public sealed class SchemaValidator
{
    public const int MaxIdLength = 64;
    private static readonly Regex IdPattern = new Regex("^[A-Za-z_][A-Za-z0-9_]{0,63}$", RegexOptions.CultureInvariant);
    private static readonly Regex SuffixPattern = new Regex("^[A-Za-z][A-Za-z0-9_]{0,62}$", RegexOptions.CultureInvariant);
    private readonly ParameterTypeRegistry types;

    public SchemaValidator(ParameterTypeRegistry? types = null) { this.types = types ?? ParameterTypeRegistry.Default; }

    public static bool IsValidId(string? id) => id != null && IdPattern.IsMatch(id);

    public IReadOnlyList<SchemaIssue> Validate(ParameterSchema schema)
    {
        var issues = new List<SchemaIssue>();
        if (schema.Format is null) issues.Add(Error(SchemaIssueCode.Required, SchemaIssue.SchemaObject, "format", "не задан формат, ожидается \"" + ParameterSchema.FormatName + "\""));
        else if (schema.Format != ParameterSchema.FormatName)
            issues.Add(Error(SchemaIssueCode.UnsupportedFormat, SchemaIssue.SchemaObject, "format", "ожидается \"" + ParameterSchema.FormatName + "\""));
        if (schema.Version is null) issues.Add(Error(SchemaIssueCode.Required, SchemaIssue.SchemaObject, "version", "не задана версия схемы"));
        else if (schema.Version < 1) issues.Add(Error(SchemaIssueCode.UnsupportedVersion, SchemaIssue.SchemaObject, "version", "версия должна быть не меньше 1"));
        else if (schema.Version > ParameterSchema.CurrentVersion)
            issues.Add(Warning(SchemaIssueCode.UnsupportedVersion, SchemaIssue.SchemaObject, "version",
                "версия новее поддерживаемой (" + ParameterSchema.CurrentVersion.ToString(CultureInfo.InvariantCulture) + "); неизвестные поля сохраняются без изменений"));

        CheckIds(schema.Parameters, parameter => parameter.Id, "Параметр", issues, reserved: true);
        CheckIds(schema.Enums, item => item.Id, "Справочник", issues, reserved: false);
        CheckIds(schema.Templates, template => template.Id, "Шаблон", issues, reserved: false);
        for (var i = 0; i < schema.Parameters.Count; i++) CheckParameter(schema, schema.Parameters[i], Name("Параметр", schema.Parameters[i].Id, i), issues);
        for (var i = 0; i < schema.Enums.Count; i++) CheckEnum(schema.Enums[i], Name("Справочник", schema.Enums[i].Id, i), issues);
        for (var i = 0; i < schema.Templates.Count; i++) CheckTemplate(schema, schema.Templates[i], Name("Шаблон", schema.Templates[i].Id, i), issues);
        CheckCycles(schema, issues);
        CheckMigration(schema, issues);
        return issues;
    }

    private static void CheckIds<T>(IReadOnlyList<T> items, Func<T, string?> id, string kind, List<SchemaIssue> issues, bool reserved)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++)
        {
            var value = id(items[i]);
            var name = Name(kind, value, i);
            if (string.IsNullOrEmpty(value)) { issues.Add(Error(SchemaIssueCode.Required, name, "id", "не задан id")); continue; }
            if (!IsValidId(value))
                issues.Add(Error(SchemaIssueCode.InvalidId, name, "id", "допустимы латиница, цифры и «_», первый символ не цифра, длина до " + MaxIdLength.ToString(CultureInfo.InvariantCulture)));
            if (reserved && ParameterSchema.ReservedIds.Any(item => ParameterSchema.SameId(item, value)))
                issues.Add(Error(SchemaIssueCode.ReservedId, name, "id", "имя зарезервировано для системного поля XDATA"));
            if (!seen.Add(value!)) issues.Add(Error(SchemaIssueCode.DuplicateId, name, "id", "id повторяется (регистр не учитывается)"));
        }
    }

    private void CheckParameter(ParameterSchema schema, SchemaParameter parameter, string name, List<SchemaIssue> issues)
    {
        if (string.IsNullOrEmpty(parameter.Caption)) issues.Add(Error(SchemaIssueCode.Required, name, "caption", "не задано отображаемое имя"));
        if (string.IsNullOrEmpty(parameter.Type)) { issues.Add(Error(SchemaIssueCode.Required, name, "type", "не задан тип")); return; }
        var type = types.Find(parameter.Type);
        if (type is null)
        {
            // A type of a newer plugin version is kept and shown as a read-only string (TZXDATA 11).
            issues.Add(Warning(SchemaIssueCode.UnknownType, name, "type", "неизвестный тип \"" + parameter.Type + "\"; параметр будет только для чтения"));
            return;
        }
        var kind = type.Kind;
        NotApplicable(parameter.Enum != null && kind != ParameterKind.Enum, name, "enum", "Enum", issues);
        NotApplicable(parameter.Format != null && kind != ParameterKind.CalculatedString, name, "format", "CalculatedString", issues);
        NotApplicable(parameter.Persist != null && kind != ParameterKind.CalculatedString, name, "persist", "CalculatedString", issues);
        NotApplicable(parameter.Columns != null && kind != ParameterKind.Table, name, "columns", "Table", issues);
        NotApplicable(parameter.GroupBy != null && kind != ParameterKind.Table, name, "groupBy", "Table", issues);
        NotApplicable(parameter.Key != null && kind != ParameterKind.Table, name, "key", "Table", issues);
        NotApplicable(parameter.Fields != null && kind != ParameterKind.Repeat, name, "fields", "Repeat", issues);

        if (kind == ParameterKind.Enum)
        {
            if (string.IsNullOrEmpty(parameter.Enum)) issues.Add(Error(SchemaIssueCode.Required, name, "enum", "не задан справочник"));
            else if (schema.FindEnum(parameter.Enum) is null) issues.Add(Error(SchemaIssueCode.UnknownReference, name, "enum", "справочник \"" + parameter.Enum + "\" не найден"));
        }
        if (kind == ParameterKind.CalculatedString) CheckFormat(schema, parameter.Format, name, issues);
        if (kind == ParameterKind.Table) CheckTable(schema, parameter, name, issues);
        if (kind == ParameterKind.Repeat) CheckRepeat(schema, parameter, name, issues);
        if (parameter.Editor != null) CheckEditor(parameter.Editor, kind, name, issues);
        if (parameter.Default != null && type.CheckValue(parameter.Default, parameter, schema) is string problem)
            issues.Add(Error(SchemaIssueCode.InvalidDefault, name, "default", problem));
    }

    private void CheckFormat(ParameterSchema schema, string? format, string name, List<SchemaIssue> issues)
    {
        if (string.IsNullOrEmpty(format)) { issues.Add(Error(SchemaIssueCode.Required, name, "format", "не задана строка формата")); return; }
        var fragments = CalculatedFormat.Parse(format!, out var error);
        if (error != null) issues.Add(Error(SchemaIssueCode.InvalidFormat, name, "format", error));
        foreach (var reference in fragments.Where(fragment => fragment.Reference != null))
        {
            if (reference.IsExplicitEntityProperty) continue;
            var target = schema.FindParameter(reference.Reference) ?? RepeatField(schema, reference.Reference);
            if (target is null)
            {
                if (reference.UseKey)
                    issues.Add(Error(SchemaIssueCode.InvalidFormat, name, "format", FormulaSet.Reference(reference) + " допустимо только для Enum"));
                else if (!EntityProperties.IsGeometryId(reference.Reference!))
                    issues.Add(Warning(SchemaIssueCode.UnknownReference, name, "format", FormulaSet.Reference(reference) +
                        ": параметр не найден в схеме; будет прочитан как атрибут блока"));
            }
            else if (reference.UseKey && Kind(target) != ParameterKind.Enum)
                issues.Add(Error(SchemaIssueCode.InvalidFormat, name, "format", "@@[" + reference.Reference + ":key] допустимо только для Enum"));
            else if (Kind(target) == ParameterKind.Table)
                issues.Add(Error(SchemaIssueCode.InvalidFormat, name, "format", "@@[" + reference.Reference + "]: Table нельзя подставить в строку"));
            else if (Kind(target) == ParameterKind.Repeat)
                issues.Add(Error(SchemaIssueCode.InvalidFormat, name, "format", "@@[" + reference.Reference + "]: Repeat нельзя подставить в строку; укажите поле записи, например @@[" +
                    target.Id + "_1_" + (target.Fields?.FirstOrDefault()?.Suffix ?? "поле") + "]"));
        }
    }

    private void CheckTable(ParameterSchema schema, SchemaParameter parameter, string name, List<SchemaIssue> issues)
    {
        if (parameter.Columns is null || parameter.Columns.Count == 0) { issues.Add(Error(SchemaIssueCode.Required, name, "columns", "не заданы колонки таблицы")); return; }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in parameter.Columns)
        {
            var column = schema.FindParameter(id);
            if (column is null) { issues.Add(Error(SchemaIssueCode.UnknownReference, name, "columns", "колонка \"" + id + "\": параметр не найден")); continue; }
            if (!seen.Add(id)) issues.Add(Error(SchemaIssueCode.DuplicateReference, name, "columns", "колонка \"" + id + "\" повторяется"));
            var type = types.Find(column.Type);
            if (type != null && !type.IsScalar)
                issues.Add(Error(SchemaIssueCode.InvalidColumn, name, "columns", "колонка \"" + id + "\": " + type.Name + " нельзя вложить в Table"));
            else if (type?.Kind == ParameterKind.CalculatedString && column.Persist == true)
                issues.Add(Error(SchemaIssueCode.InvalidColumn, name, "columns", "колонка \"" + id + "\": CalculatedString с persist нельзя вложить в Table"));
        }
        if (parameter.GroupBy != null)
        {
            if (!parameter.Columns.Any(id => ParameterSchema.SameId(id, parameter.GroupBy)))
                issues.Add(Error(SchemaIssueCode.UnknownReference, name, "groupBy", "\"" + parameter.GroupBy + "\" не является колонкой таблицы"));
            else if (Kind(schema.FindParameter(parameter.GroupBy)) != ParameterKind.Enum)
                issues.Add(Error(SchemaIssueCode.InvalidColumn, name, "groupBy", "группировать можно только по колонке Enum"));
        }
        if (parameter.Key != null && !parameter.Columns.Any(id => ParameterSchema.SameId(id, parameter.Key)))
            issues.Add(Error(SchemaIssueCode.UnknownReference, name, "key", "\"" + parameter.Key + "\" не является колонкой таблицы"));
    }

    /// <summary>
    /// <c>Repeat</c> (issue #61): every field maps a suffix to a scalar parameter, and the instance Ids
    /// <c>&lt;id&gt;_&lt;n&gt;_&lt;suffix&gt;</c> are valid XDATA Ids that do not collide with declared parameters.
    /// </summary>
    private void CheckRepeat(ParameterSchema schema, SchemaParameter parameter, string name, List<SchemaIssue> issues)
    {
        if (parameter.Fields is null || parameter.Fields.Count == 0) { issues.Add(Error(SchemaIssueCode.Required, name, "fields", "не заданы поля записи")); return; }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in parameter.Fields)
        {
            var path = "fields." + field.Suffix;
            if (!SuffixPattern.IsMatch(field.Suffix))
                issues.Add(Error(SchemaIssueCode.InvalidId, name, path, "суффикс поля: латиница, цифры и «_», первый символ не цифра и не «_»"));
            else if (parameter.Id != null && IsValidId(parameter.Id) &&
                     RepeatItems.ItemId(parameter.Id, RepeatItems.CheckedNumber, field.Suffix).Length > MaxIdLength)
                issues.Add(Error(SchemaIssueCode.InvalidId, name, path, "Id записи " + RepeatItems.ItemId(parameter.Id, RepeatItems.CheckedNumber, field.Suffix) +
                    " длиннее " + MaxIdLength.ToString(CultureInfo.InvariantCulture) + " символов"));
            if (!seen.Add(field.Suffix)) issues.Add(Error(SchemaIssueCode.DuplicateReference, name, path, "суффикс повторяется (регистр не учитывается)"));
            var target = schema.FindParameter(field.Parameter);
            if (target is null) { issues.Add(Error(SchemaIssueCode.UnknownReference, name, path, "параметр \"" + field.Parameter + "\" не найден")); continue; }
            var type = types.Find(target.Type);
            if (type != null && !RepeatItems.IsFieldType(target, types))
                issues.Add(Error(SchemaIssueCode.InvalidColumn, name, path, "параметр \"" + field.Parameter + "\": " + type.Name +
                    " нельзя сделать полем записи (допустимы String, Double, Integer, Boolean, Enum)"));
        }
        if (parameter.Id is null) return;
        foreach (var other in schema.Parameters)
            if (other.Id != null && !ReferenceEquals(other, parameter) && RepeatItems.TryParse(parameter, other.Id, out _, out _))
                issues.Add(Error(SchemaIssueCode.DuplicateId, name, "fields", "параметр " + other.Id + " совпадает с Id поля записи " + parameter.Id));
    }

    /// <summary>The field parameter behind a record field Id such as <c>spec_2_Name</c>, or null.</summary>
    private SchemaParameter? RepeatField(ParameterSchema schema, string? id)
    {
        foreach (var repeat in schema.Parameters)
            if (RepeatItems.IsRepeat(repeat, types) && RepeatItems.TryParse(repeat, id, out _, out var field))
                return schema.FindParameter(field!.Parameter);
        return null;
    }

    private static void CheckEditor(ParameterEditor editor, ParameterKind kind, string name, List<SchemaIssue> issues)
    {
        var numeric = kind == ParameterKind.Double || kind == ParameterKind.Integer;
        NotApplicable(editor.Precision != null && kind != ParameterKind.Double, name, "editor.precision", "Double", issues);
        NotApplicable(editor.Min != null && !numeric, name, "editor.min", "Double/Integer", issues);
        NotApplicable(editor.Max != null && !numeric, name, "editor.max", "Double/Integer", issues);
        NotApplicable(editor.MaxLength != null && kind != ParameterKind.String, name, "editor.maxLength", "String", issues);
        NotApplicable(editor.Multiline != null && kind != ParameterKind.String, name, "editor.multiline", "String", issues);
        NotApplicable(editor.AllowCustom != null && kind != ParameterKind.Enum, name, "editor.allowCustom", "Enum", issues);
        if (editor.Precision < 0 || editor.Precision > 15) issues.Add(Error(SchemaIssueCode.InvalidEditor, name, "editor.precision", "допустимо от 0 до 15"));
        if (editor.MaxLength < 1 || editor.MaxLength > ParameterTypeRegistry.MaxStringBytes)
            issues.Add(Error(SchemaIssueCode.InvalidEditor, name, "editor.maxLength", "допустимо от 1 до " + ParameterTypeRegistry.MaxStringBytes.ToString(CultureInfo.InvariantCulture)));
        if (editor.Min > editor.Max) issues.Add(Error(SchemaIssueCode.InvalidEditor, name, "editor.min", "min больше max"));
        if (editor.VstColumn < 1 || editor.VstColumn > 4) issues.Add(Error(SchemaIssueCode.InvalidEditor, name, "editor.vstColumn", "допустимы колонки VST от 1 до 4"));
    }

    private static void CheckEnum(SchemaEnum item, string name, List<SchemaIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < item.Items.Count; i++)
        {
            var key = item.Items[i].Key;
            var itemName = name + " / элемент " + (string.IsNullOrEmpty(key) ? "#" + (i + 1).ToString(CultureInfo.InvariantCulture) : key);
            if (string.IsNullOrEmpty(key)) { issues.Add(Error(SchemaIssueCode.Required, itemName, "key", "не задан ключ")); continue; }
            if (key!.Trim() != key) issues.Add(Error(SchemaIssueCode.InvalidValue, itemName, "key", "ключ не может начинаться или заканчиваться пробелом"));
            if (ParameterTypeRegistry.Utf8Length(key) > ParameterTypeRegistry.MaxStringBytes)
                issues.Add(Error(SchemaIssueCode.InvalidValue, itemName, "key", "ключ длиннее " + ParameterTypeRegistry.MaxStringBytes.ToString(CultureInfo.InvariantCulture) + " байт UTF-8"));
            if (!seen.Add(key)) issues.Add(Error(SchemaIssueCode.DuplicateId, itemName, "key", "ключ повторяется в справочнике"));
        }
    }

    private void CheckTemplate(ParameterSchema schema, SchemaTemplate template, string name, List<SchemaIssue> issues)
    {
        if (template.EntityTypes != null && template.EntityTypes.Any(string.IsNullOrWhiteSpace))
            issues.Add(Error(SchemaIssueCode.InvalidValue, name, "entityTypes", "пустой тип примитива"));
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in template.Parameters)
        {
            if (string.IsNullOrEmpty(reference.Id)) { issues.Add(Error(SchemaIssueCode.Required, name, "parameters", "ссылка на параметр без id")); continue; }
            var parameter = schema.FindParameter(reference.Id);
            if (parameter is null) { issues.Add(Error(SchemaIssueCode.UnknownReference, name, "parameters", "параметр \"" + reference.Id + "\" не найден")); continue; }
            if (!seen.Add(reference.Id!)) issues.Add(Error(SchemaIssueCode.DuplicateReference, name, "parameters", "параметр \"" + reference.Id + "\" повторяется"));
            if (Kind(parameter) == ParameterKind.CalculatedString && reference.Default is JsonString text)
            {
                if (text.Value.Length == 0) continue;
                overrides[reference.Id!] = text.Value;
                CheckFormat(schema, text.Value, name + " / " + reference.Id + ".default", issues);
            }
            else if (reference.Default != null && types.Find(parameter.Type)?.CheckValue(reference.Default, parameter, schema) is string problem)
                issues.Add(Error(SchemaIssueCode.InvalidDefault, name, "parameters", reference.Id + ".default: " + problem));
        }
        if (overrides.Count != 0) CheckCycles(schema, issues, overrides, name);
    }

    /// <summary>Depth-first search over CalculatedString → CalculatedString references; each cycle is reported once.</summary>
    private void CheckCycles(ParameterSchema schema, List<SchemaIssue> issues, Dictionary<string, string>? overrides = null, string? template = null)
    {
        var formulas = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in schema.Parameters)
            if (parameter.Id != null && Kind(parameter) == ParameterKind.CalculatedString && parameter.Format != null && !formulas.ContainsKey(parameter.Id))
                formulas[parameter.Id] = CalculatedFormat.References(
                    overrides != null && overrides.TryGetValue(parameter.Id, out var format) ? format : parameter.Format).ToList();
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var path = new List<string>();
        void Visit(string id)
        {
            state[id] = 1;
            path.Add(id);
            foreach (var next in formulas[id].Where(formulas.ContainsKey))
            {
                var canonical = formulas.Keys.First(key => ParameterSchema.SameId(key, next));
                if (!state.TryGetValue(canonical, out var mark)) Visit(canonical);
                else if (mark == 1)
                {
                    var cycle = path.Skip(path.FindIndex(item => ParameterSchema.SameId(item, canonical))).Concat(new[] { canonical });
                    if (overrides != null && !cycle.Any(overrides.ContainsKey)) continue;
                    issues.Add(Error(SchemaIssueCode.CyclicFormat, template ?? "Параметр " + canonical, "format", "циклическая ссылка: " + string.Join(" → ", cycle)));
                }
            }
            path.RemoveAt(path.Count - 1);
            state[id] = 2;
        }
        foreach (var id in formulas.Keys.ToList())
            if (!state.ContainsKey(id)) Visit(id);
    }

    /// <summary>
    /// The table of correspondence of <c>VELEC_MIGRATE</c> (TZXDATA stage 9, <see cref="MigrationMap"/>): fields go to
    /// scalar parameters, lists to <c>Table</c> parameters and their columns; a rename goes to a parameter of the schema
    /// in one step.
    /// </summary>
    private void CheckMigration(ParameterSchema schema, List<SchemaIssue> issues)
    {
        var section = schema.Extra.FirstOrDefault(item => string.Equals(item.Key, MigrationMap.SectionName, StringComparison.OrdinalIgnoreCase));
        if (section.Value is null) return;
        const string name = "Миграция";
        if (!(section.Value is JsonObject migration))
        {
            issues.Add(Error(SchemaIssueCode.InvalidFieldType, name, MigrationMap.SectionName, "ожидается объект"));
            return;
        }
        SchemaParameter? Find(string id) => schema.FindParameter(id);
        foreach (var item in migration)
        {
            var field = MigrationMap.SectionName + "." + item.Key;
            if (string.Equals(item.Key, MigrationMap.FieldsName, StringComparison.OrdinalIgnoreCase))
                foreach (var entry in Map(item.Value, field, name, issues))
                {
                    var kind = Kind(Find(entry.Value));
                    if (Find(entry.Value) is null || ParameterSchema.ReservedIds.Contains(entry.Value, StringComparer.OrdinalIgnoreCase))
                        issues.Add(Error(SchemaIssueCode.UnknownReference, name, field + "." + entry.Key, "параметр \"" + entry.Value + "\" не описан в схеме"));
                    else if (kind == ParameterKind.Table || kind == ParameterKind.CalculatedString || kind == ParameterKind.Repeat)
                        issues.Add(Error(SchemaIssueCode.InvalidValue, name, field + "." + entry.Key, "поле переносится только в параметр со значением, не в " + Find(entry.Value)!.Type));
                }
            else if (string.Equals(item.Key, MigrationMap.TablesName, StringComparison.OrdinalIgnoreCase))
            {
                if (!(item.Value is JsonObject tables)) { issues.Add(Error(SchemaIssueCode.InvalidFieldType, name, field, "ожидается объект")); continue; }
                foreach (var table in tables)
                {
                    var path = field + "." + table.Key;
                    if (!(table.Value is JsonObject json)) { issues.Add(Error(SchemaIssueCode.InvalidFieldType, name, path, "ожидается объект")); continue; }
                    var target = json.FirstOrDefault(member => string.Equals(member.Key, MigrationMap.TableName, StringComparison.OrdinalIgnoreCase)).Value;
                    if (!(target is JsonString id)) { issues.Add(Error(SchemaIssueCode.Required, name, path + "." + MigrationMap.TableName, "ожидается Id параметра Table")); continue; }
                    var parameter = Find(id.Value);
                    if (parameter is null || Kind(parameter) != ParameterKind.Table)
                    {
                        issues.Add(Error(SchemaIssueCode.UnknownReference, name, path + "." + MigrationMap.TableName, "параметр Table \"" + id.Value + "\" не описан в схеме"));
                        continue;
                    }
                    foreach (var member in json.Where(member => !string.Equals(member.Key, MigrationMap.TableName, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!string.Equals(member.Key, MigrationMap.ColumnsName, StringComparison.OrdinalIgnoreCase))
                        {
                            issues.Add(Warning(SchemaIssueCode.NotApplicable, name, path + "." + member.Key, "неизвестное поле не используется"));
                            continue;
                        }
                        foreach (var column in Map(member.Value, path + "." + member.Key, name, issues))
                            if (parameter.Columns?.Any(c => ParameterSchema.SameId(c, column.Value)) != true)
                                issues.Add(Error(SchemaIssueCode.InvalidColumn, name, path + "." + member.Key + "." + column.Key,
                                    "\"" + column.Value + "\" не является колонкой " + parameter.Id));
                    }
                }
            }
            else if (string.Equals(item.Key, MigrationMap.RenameName, StringComparison.OrdinalIgnoreCase))
            {
                var renames = Map(item.Value, field, name, issues).ToList();
                foreach (var entry in renames)
                {
                    var path = field + "." + entry.Key;
                    if (!IsValidId(entry.Key) || !IsValidId(entry.Value)) issues.Add(Error(SchemaIssueCode.InvalidId, name, path, "недопустимый Id"));
                    else if (ParameterSchema.ReservedIds.Contains(entry.Key, StringComparer.OrdinalIgnoreCase) || ParameterSchema.ReservedIds.Contains(entry.Value, StringComparer.OrdinalIgnoreCase))
                        issues.Add(Error(SchemaIssueCode.ReservedId, name, path, "системный Id не переименовывается"));
                    else if (Find(entry.Value) is null) issues.Add(Error(SchemaIssueCode.UnknownReference, name, path, "параметр \"" + entry.Value + "\" не описан в схеме"));
                    else if (ParameterSchema.SameId(entry.Key, entry.Value)) issues.Add(Error(SchemaIssueCode.InvalidValue, name, path, "Id переименовывается в себя"));
                    else if (renames.Any(other => ParameterSchema.SameId(other.Key, entry.Value)))
                        issues.Add(Error(SchemaIssueCode.InvalidValue, name, path, "цепочка переименований: \"" + entry.Value + "\" тоже переименовывается"));
                    else if (Find(entry.Key) != null)
                        issues.Add(Warning(SchemaIssueCode.InvalidValue, name, path, "параметр \"" + entry.Key + "\" ещё описан в схеме; его значения будут переименованы"));
                }
            }
            else issues.Add(Warning(SchemaIssueCode.NotApplicable, name, field, "неизвестное поле не используется"));
        }
    }

    /// <summary>A JSON object of strings; other values are reported.</summary>
    private static IEnumerable<KeyValuePair<string, string>> Map(JsonValue value, string field, string name, List<SchemaIssue> issues)
    {
        if (!(value is JsonObject map))
        {
            issues.Add(Error(SchemaIssueCode.InvalidFieldType, name, field, "ожидается объект"));
            yield break;
        }
        foreach (var entry in map)
        {
            if (entry.Value is JsonString text) yield return new KeyValuePair<string, string>(entry.Key, text.Value);
            else issues.Add(Error(SchemaIssueCode.InvalidFieldType, name, field + "." + entry.Key, "ожидается строка с Id"));
        }
    }

    private ParameterKind? Kind(SchemaParameter? parameter) => types.Find(parameter?.Type)?.Kind;

    private static void NotApplicable(bool condition, string name, string field, string type, List<SchemaIssue> issues)
    {
        if (condition) issues.Add(Warning(SchemaIssueCode.NotApplicable, name, field, "поле применимо только к типу " + type + " и не используется"));
    }

    private static string Name(string kind, string? id, int index) =>
        kind + " " + (string.IsNullOrEmpty(id) ? "#" + (index + 1).ToString(CultureInfo.InvariantCulture) : id);

    private static SchemaIssue Error(SchemaIssueCode code, string name, string field, string message) => new SchemaIssue(code, name, field, message);
    private static SchemaIssue Warning(SchemaIssueCode code, string name, string field, string message) =>
        new SchemaIssue(code, name, field, message, SchemaIssueSeverity.Warning);
}
