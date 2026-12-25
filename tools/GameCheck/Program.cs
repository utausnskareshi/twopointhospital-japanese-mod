using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TPHJapanesePatcher.Core;

// GameCheck list
//     Prints the folder of every installed copy of Two Point Hospital, one per line (UTF-8).
// GameCheck check <plugin.dll> <BepInEx core folder> <Code.json> <game folder>...
//     Checks that everything the plugin uses exists in each copy of the game: the types and
//     members it was compiled against, the methods and fields it looks up by name, and the
//     parameters, results and fields that its patches ask Harmony for.
//     Also looks for the English messages that Code.json replaces in the game's code. Each of them
//     has to exist in at least one copy (some are only in one edition, so this is only a warning if
//     there is one copy), with the same placeholders and tags as its translation.
//     Exit code 1 if something is missing.

if (args is ["list"])
{
    Console.OutputEncoding = new UTF8Encoding(false);
    foreach (var game in GameLocator.FindAll(EpicEnvironment.FromSystem(), SteamEnvironment.FromSystem()))
        Console.WriteLine(game.Directory);
    return 0;
}
if (args is ["check", var plugin, var bepInExCore, var codeJson, .. var games] && games.Length > 0)
{
    var texts = LoadCodeTexts(codeJson);
    var unseen = new HashSet<CodeText>(texts);
    var ok = true;
    foreach (var game in games)
        ok &= Check(plugin, bepInExCore, game, texts, unseen);
    foreach (var text in unseen)
        Console.WriteLine(games.Length > 1 ? $"  NG not in any copy of the game: {text.Term}" : $"  not in this edition: {text.Term}");
    return ok && (unseen.Count == 0 || games.Length == 1) ? 0 : 1;
}
Console.Error.WriteLine("usage: GameCheck list | GameCheck check <plugin.dll> <BepInEx core folder> <Code.json> <game folder>...");
return 2;

static bool Check(string pluginPath, string bepInExCore, string gameDir, List<CodeText> texts, HashSet<CodeText> unseen)
{
    using var resolver = new DefaultAssemblyResolver();
    foreach (var dir in resolver.GetSearchDirectories())
        resolver.RemoveSearchDirectory(dir);
    resolver.AddSearchDirectory(Path.Combine(gameDir, GameIds.DataFolderName, "Managed"));
    resolver.AddSearchDirectory(bepInExCore);
    using var plugin = ModuleDefinition.ReadModule(pluginPath, new ReaderParameters { AssemblyResolver = resolver });

    var missing = new List<string>();
    var references = 0;
    foreach (var type in plugin.GetTypeReferences())
    {
        references++;
        if (!Exists(type.Resolve)) missing.Add("type " + type.FullName);
    }
    foreach (var member in plugin.GetMemberReferences())
    {
        references++;
        if (!Exists(member.Resolve)) missing.Add("member " + member.FullName);
    }

    var methods = plugin.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).ToList();
    var lookups = methods.SelectMany(FindLookups).ToList();
    missing.AddRange(lookups.Select(l => l.Problem()).OfType<string>());
    var patches = methods.SelectMany(FindPatches).ToList();
    missing.AddRange(patches.SelectMany(p => PatchProblems(p.Patch, p.Target)));
    if (lookups.Count == 0 || patches.Count == 0)
        missing.Add("(no lookups by name or no patches found in the plugin; GameCheck has to be adapted)");

    using var program = ModuleDefinition.ReadModule(Path.Combine(gameDir, GameIds.DataFolderName, "Managed", "Assembly-CSharp.dll"));
    var found = 0;
    foreach (var text in texts)
    {
        var english = FindEnglish(program, text);
        if (english == null) continue;
        found++;
        unseen.Remove(text);
        if (!Markup(english).SequenceEqual(Markup(text.Japanese)))
            missing.Add($"placeholders or tags differ: {text.Term}");
    }

    Console.WriteLine($"  {(missing.Count == 0 ? "OK" : "NG")} {gameDir} (version {GameIds.ReadGameVersion(gameDir) ?? "?"}): " +
                      $"{references} references, {lookups.Count} lookups by name, {patches.Count} patches, {missing.Count} missing; " +
                      $"{found} of {texts.Count} messages in the code");
    foreach (var m in missing)
        Console.WriteLine("       " + m);
    return missing.Count == 0;
}

// Code.json: { "Code/<class>.<method>/<description>": { "src": "<hash of the English text>", "ja": "..." }, ... }
static List<CodeText> LoadCodeTexts(string path)
{
    using var json = JsonDocument.Parse(File.ReadAllText(path));
    return [.. json.RootElement.EnumerateObject().Select(entry => new CodeText(entry.Name,
        entry.Value.GetProperty("src").GetString()!, entry.Value.GetProperty("ja").GetString()!))];
}

static string? FindEnglish(ModuleDefinition program, CodeText text)
{
    var target = text.Term.Split('/')[1];
    var dot = target.LastIndexOf('.');
    return program.GetType("TH20." + target[..dot])?.Methods
        .Where(m => m.Name == target[(dot + 1)..] && m.HasBody)
        .SelectMany(m => m.Body.Instructions)
        .Select(i => i.Operand as string)
        .FirstOrDefault(s => s != null && Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(s)))[..10] == text.SourceHash);
}

// Two digits ("{0:00}") are needed for dates like 01/02 only, so the translation may write "{0}".
static IEnumerable<string> Markup(string text) => Regex.Matches(Regex.Replace(text, @"\{(\d+):00\}", "{$1}"), @"\{\d+[^{}]*\}|<[^<>]+>")
    .Select(m => m.Value).Order(StringComparer.Ordinal);

static bool Exists(Func<object?> resolve)
{
    try
    {
        return resolve() != null;
    }
    catch (AssemblyResolutionException)
    {
        return false;
    }
}

// AccessTools.Method(typeof(T), "name", ...), AccessTools.FieldRefAccess<T, F>("name"), typeof(T).GetField("name")
// and the plugin's own KeepWordsIn(typeof(T), "method", "field", ...).
static IEnumerable<Lookup> FindLookups(MethodDefinition method)
{
    var types = new List<TypeReference>();
    var names = new List<string>();
    var typesBeforeName = 0;
    foreach (var instruction in method.Body.Instructions)
    {
        switch (instruction.Operand)
        {
            case TypeReference t when instruction.OpCode == OpCodes.Ldtoken:
                types.Add(t);
                break;
            case string name:
                if (names.Count == 0) typesBeforeName = types.Count;
                names.Add(name);
                break;
            case MethodReference call when call.Name != "GetTypeFromHandle":
                var owner = typesBeforeName > 0 ? types[typesBeforeName - 1] : null;
                if (names.Count > 0 && call is GenericInstanceMethod { Name: "FieldRefAccess" } access)
                {
                    yield return new Lookup(access.GenericArguments[0], names[0], LookupKind.Field) { FieldType = access.GenericArguments[1] };
                }
                else if (names.Count > 0 && owner != null && call.Name == "KeepWordsIn")
                {
                    yield return new Lookup(owner, names[0], LookupKind.DeclaredMethod);
                    var label = method.Module.GetTypeReferences().First(t => t.FullName == "TMPro.TMP_Text");
                    foreach (var field in names.Skip(1))
                        yield return new Lookup(owner, field, LookupKind.Field) { FieldType = label };
                }
                else if (names.Count > 0 && owner != null && call.DeclaringType.FullName is "HarmonyLib.AccessTools" or "System.Type")
                {
                    var parameters = types.Skip(typesBeforeName).ToArray(); // the types after the name
                    yield return new Lookup(owner!, names[0], call.Name switch
                    {
                        "Method" or "GetMethod" => LookupKind.Method,
                        "DeclaredMethod" => LookupKind.DeclaredMethod,
                        "PropertyGetter" => LookupKind.Getter,
                        "Field" or "GetField" => LookupKind.Field,
                        _ => LookupKind.Unknown,
                    }) { Parameters = parameters.Length > 0 ? parameters : null };
                }
                types.Clear();
                names.Clear();
                typesBeforeName = 0;
                break;
        }
    }
}

// Patch(() => <lookup>, prefix: "name") in the plugin: the function "name" and the lookup of the method it changes.
static IEnumerable<(MethodDefinition Patch, Lookup? Target)> FindPatches(MethodDefinition method)
{
    MethodDefinition? find = null;
    string? name = null;
    foreach (var instruction in method.Body.Instructions)
    {
        if (instruction.OpCode == OpCodes.Ldftn && instruction.Operand is MethodReference function)
            find = function.Resolve();
        else if (instruction.Operand is string text)
            name = text;
        else if (instruction.Operand is MethodReference { Name: "Patch", DeclaringType.FullName: "TPHJapanese.Patches" } call && find != null)
        {
            // A function with a class of its own gets what it looks for from outside (KeepWordsIn, Code.json).
            if (find.DeclaringType.Name == "<>c")
                yield return (call.DeclaringType.Resolve().Methods.Single(m => m.Name == name), FindLookups(find).LastOrDefault());
        }
    }
}

// Harmony gives a patch what the names of its parameters stand for: a parameter of the changed method with
// the same name, "__instance", "__result", or "___x" for its field "x".
static IEnumerable<string> PatchProblems(MethodDefinition patch, Lookup? lookup)
{
    if (lookup == null)
    {
        yield return $"{patch.Name}: unknown kind of lookup (GameCheck has to be adapted)";
        yield break;
    }
    if (lookup.FindMethod() is not { } target) yield break; // reported as a missing lookup
    foreach (var parameter in patch.Parameters)
    {
        var wanted = (parameter.ParameterType as ByReferenceType)?.ElementType ?? parameter.ParameterType;
        var actual = parameter.Name switch
        {
            "instructions" or "__originalMethod" => wanted,
            "__instance" => target.DeclaringType,
            "__result" => target.ReturnType,
            _ when parameter.Name.StartsWith("___") => Lookup.FindField(target.DeclaringType, parameter.Name[3..])?.FieldType,
            _ => target.Parameters.FirstOrDefault(p => p.Name == parameter.Name)?.ParameterType,
        };
        if (actual is ByReferenceType reference) actual = reference.ElementType;
        if (actual == null)
            yield return $"{patch.Name}: {target.FullName} has no {parameter.Name}";
        else if (!Lookup.IsA(actual, wanted))
            yield return $"{patch.Name}: {parameter.Name} of {target.FullName} is not {wanted.FullName} but {actual.FullName}";
    }
}

/// <summary>A translation of a message that is written in the game's code.</summary>
record CodeText(string Term, string SourceHash, string Japanese);

enum LookupKind { Unknown, Method, DeclaredMethod, Getter, Field }

/// <summary>Something of the game that the plugin looks for by its name while the game is running.</summary>
record Lookup(TypeReference Owner, string Name, LookupKind Kind)
{
    /// <summary>Types of the method's parameters, if the plugin names them (needed if there are several methods of that name).</summary>
    public TypeReference[]? Parameters { get; init; }
    public TypeReference? FieldType { get; init; }

    /// <summary>What is wrong, or null.</summary>
    public string? Problem()
    {
        var name = $"by name: {Owner.FullName}.{Name}";
        switch (Kind)
        {
            case LookupKind.Unknown:
                return name + " (unknown kind of lookup; GameCheck has to be adapted)";
            case LookupKind.Field:
                var field = FindField(Owner, Name);
                if (field == null) return name;
                return FieldType == null || IsA(field.FieldType, FieldType) ? null : $"{name} is not {FieldType.FullName} but {field.FieldType.FullName}";
            default:
                return FindMethod() != null ? null : name + (FindMethods().Count > 1 ? " (there are several)" : "");
        }
    }

    public MethodDefinition? FindMethod() => FindMethods() is [var method] ? method : null;

    private List<MethodDefinition> FindMethods()
    {
        foreach (var type in Hierarchy(Owner))
        {
            var found = type.Methods.Where(m => m.Name == (Kind == LookupKind.Getter ? "get_" : "") + Name
                && (Parameters == null || m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(Parameters.Select(p => p.FullName)))).ToList();
            if (found.Count > 0 || Kind == LookupKind.DeclaredMethod) return found;
        }
        return [];
    }

    public static FieldDefinition? FindField(TypeReference owner, string name) =>
        Hierarchy(owner).Select(t => t.Fields.FirstOrDefault(f => f.Name == name)).FirstOrDefault(f => f != null);

    public static bool IsA(TypeReference type, TypeReference wanted) =>
        type.FullName == wanted.FullName || wanted.FullName == "System.Object" || Hierarchy(type).Any(t => t.FullName == wanted.FullName);

    /// <summary>The type and its base types.</summary>
    private static IEnumerable<TypeDefinition> Hierarchy(TypeReference type)
    {
        for (var t = Resolve(type); t != null; t = t.BaseType == null ? null : Resolve(t.BaseType))
            yield return t;

        static TypeDefinition? Resolve(TypeReference reference)
        {
            try
            {
                return reference.Resolve();
            }
            catch (AssemblyResolutionException)
            {
                return null;
            }
        }
    }
}
