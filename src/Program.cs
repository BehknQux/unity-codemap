// Reads the project's C# code with the compiler's own parser and writes codemap.json for the site.
// Usage: dotnet run --project src -- <sourceDir> <outputJson> [previousSourceDir]
// With a previous copy of the code, classes and members that did not exist there are marked isNew.
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

var sourceDir = Path.GetFullPath(args.Length > 0 ? args[0] : "Assets/Scripts");
var outputPath = Path.GetFullPath(args.Length > 1 ? args[1] : "codemap.json");
var previousDir = args.Length > 2 && Directory.Exists(args[2]) ? Path.GetFullPath(args[2]) : null;

var parseOptions = new CSharpParseOptions(LanguageVersion.Latest, DocumentationMode.Parse,
    preprocessorSymbols: new[] { "UNITY_EDITOR" });
var trees = Directory.GetFiles(sourceDir, "*.cs", SearchOption.AllDirectories)
    .OrderBy(f => f, StringComparer.Ordinal)
    .Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), parseOptions, f))
    .ToList();

// CI has no Unity, so a tiny stand-in gives AddComponent<T>()/GetComponent<T>() a return type;
// without it `var b = go.AddComponent<X>(); b.Init()` loses the Init call.
var unityStub = CSharpSyntaxTree.ParseText("""
    namespace UnityEngine {
        public class Object {
            public static T Instantiate<T>(T original, params object[] rest) where T : Object => default;
            public static T FindFirstObjectByType<T>(params object[] rest) where T : Object => default;
            public static T FindAnyObjectByType<T>(params object[] rest) where T : Object => default;
            public static T FindObjectOfType<T>(params object[] rest) where T : Object => default;
            public static T[] FindObjectsByType<T>(params object[] rest) where T : Object => default;
        }
        public class GameObject : Object {
            public GameObject(params object[] rest) { }
            public T AddComponent<T>() where T : Component => default;
            public T GetComponent<T>() => default;
            public bool TryGetComponent<T>(out T component) { component = default; return false; }
            public T GetComponentInChildren<T>(params object[] rest) => default;
            public T GetComponentInParent<T>(params object[] rest) => default;
            public T[] GetComponentsInChildren<T>(params object[] rest) => default;
        }
        public class Component : Object {
            public GameObject gameObject;
            public T GetComponent<T>() => default;
            public bool TryGetComponent<T>(out T component) { component = default; return false; }
            public T GetComponentInChildren<T>(params object[] rest) => default;
            public T GetComponentInParent<T>(params object[] rest) => default;
            public T[] GetComponentsInChildren<T>(params object[] rest) => default;
        }
        public class Behaviour : Component { }
        public class MonoBehaviour : Behaviour { }
        public class ScriptableObject : Object {
            public static T CreateInstance<T>() where T : ScriptableObject => default;
        }
    }
    """, parseOptions, "UnityStub.cs");

var compilation = CSharpCompilation.Create("CodeMap", trees.Append(unityStub),
    new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

var unityCallbacks = new HashSet<string> {
    "Awake", "Start", "Update", "FixedUpdate", "LateUpdate", "OnEnable", "OnDisable", "OnDestroy",
    "OnDrawGizmos", "OnDrawGizmosSelected", "OnValidate", "OnGUI", "OnApplicationQuit", "Reset" };

var (oldTypes, oldMembers) = previousDir != null ? SyntaxKeys(previousDir, parseOptions) : (null, null);
var types = new List<object>();
var edges = new Dictionary<(string from, string to, string kind), int>();
var flows = new List<(IMethodSymbol symbol, object entry)>();
var flowCalls = new List<(FlowStep step, IMethodSymbol[] targets)>();
// "// flow: …", "// flow ask: …", "// flow loop: …"; the Turkish words (akış / soru / tekrar) also work.
var flowMarker = new Regex(@"^//\s*(?:flow|akış)(?:\s+(ask|loop|soru|tekrar))?\s*:\s*([^|]+)(?:\|(.*))?$");

foreach (var tree in trees)
{
    var model = compilation.GetSemanticModel(tree);
    var file = Path.GetRelativePath(sourceDir, tree.FilePath).Replace('\\', '/');
    var group = Path.GetDirectoryName(file)!.Replace('\\', '/');

    foreach (var decl in tree.GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
    {
        var type = model.GetDeclaredSymbol(decl);
        if (type == null) continue;
        var typeId = Id(type);

        var baseTypes = new List<string>();
        if (type.BaseType != null && IsOurs(type.BaseType))
        {
            baseTypes.Add(Id(type.BaseType));
            Edge(typeId, Id(type.BaseType), "inherits");
        }
        foreach (var i in type.Interfaces.Where(IsOurs))
        {
            baseTypes.Add(Id(i));
            Edge(typeId, Id(i), "inherits");
        }

        var members = new List<object>();
        var hasNewMembers = false;
        IEnumerable<MemberDeclarationSyntax> memberDecls = decl switch
        {
            TypeDeclarationSyntax t => t.Members.Where(m => m is not BaseTypeDeclarationSyntax),
            EnumDeclarationSyntax e => e.Members,
            _ => Enumerable.Empty<MemberDeclarationSyntax>()
        };

        foreach (var m in memberDecls)
        {
            var refs = new SortedSet<string>();
            foreach (var node in m.DescendantNodes())
                Collect(node, model, typeId, refs);
            var calls = Calls(m, model);
            var span = m.GetLocation().GetLineSpan();

            foreach (var symbol in DeclaredSymbols(m, model))
            {
                var kind = Kind(symbol);
                if (kind == null) continue;
                var valueType = symbol switch
                {
                    IFieldSymbol f => f.Type,
                    IPropertySymbol p => p.Type,
                    _ => null
                };
                if (valueType != null)
                    foreach (var used in TypeAndArgs(valueType).Where(IsOurs))
                        if (Id(used) != typeId) Edge(typeId, Id(used), "uses");

                var memberName = symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } ? type.Name : symbol.Name;
                var summary = Summary(symbol);
                if (m is BaseMethodDeclarationSyntax method && symbol is IMethodSymbol methodSymbol)
                    AddFlow(method, methodSymbol, model, typeId, memberName, file, summary);
                var memberIsNew = oldMembers != null && oldTypes.Contains(typeId)
                    && !oldMembers.Contains(MemberKey(typeId, memberName, symbol is IMethodSymbol pm ? pm.Parameters.Length : -1));
                hasNewMembers |= memberIsNew;
                members.Add(new
                {
                    name = memberName,
                    kind,
                    signature = Signature(symbol),
                    access = symbol.DeclaredAccessibility.ToString().ToLowerInvariant(),
                    isStatic = symbol.IsStatic,
                    isAbstract = symbol.IsAbstract,
                    isOverride = symbol.IsOverride,
                    unityCallback = symbol is IMethodSymbol && unityCallbacks.Contains(symbol.Name),
                    line = span.StartLinePosition.Line + 1,
                    lines = span.EndLinePosition.Line - span.StartLinePosition.Line + 1,
                    summary,
                    refs = refs.ToList(),
                    calls,
                    isNew = memberIsNew,
                });
            }
        }

        types.Add(new
        {
            id = typeId,
            name = type.Name,
            kind = decl switch
            {
                EnumDeclarationSyntax => "enum",
                InterfaceDeclarationSyntax => "interface",
                StructDeclarationSyntax => "struct",
                RecordDeclarationSyntax => "record",
                _ => "class"
            },
            ns = type.ContainingNamespace?.ToDisplayString() ?? "",
            outer = type.ContainingType != null ? Id(type.ContainingType) : null,
            file,
            group,
            line = decl.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
            isAbstract = type.IsAbstract && type.TypeKind == TypeKind.Class,
            isStatic = type.IsStatic,
            baseTypes,
            unityBase = type.BaseType != null && !IsOurs(type.BaseType) && type.BaseType.SpecialType == SpecialType.None
                ? type.BaseType.Name : null,
            summary = Summary(type),
            isNew = oldTypes != null && !oldTypes.Contains(typeId),
            hasNewMembers,
            members,
        });
    }
}

// A virtual call can lead to its own flow and to flows on any of its overrides.
var flowTargets = new Dictionary<ISymbol, List<string>>(SymbolEqualityComparer.Default);
foreach (var (symbol, _) in flows)
{
    var id = FlowId(symbol);
    for (var target = symbol; target != null; target = target.OverriddenMethod)
    {
        if (!flowTargets.TryGetValue(target.OriginalDefinition, out var ids))
            flowTargets[target.OriginalDefinition] = ids = new List<string>();
        ids.Add(id);
    }
}
foreach (var (step, targets) in flowCalls)
{
    var ids = targets.SelectMany(t => flowTargets.GetValueOrDefault(t.OriginalDefinition) ?? Enumerable.Empty<string>())
        .Distinct().ToArray();
    if (ids.Length > 0) step.calls = ids;
}

var typeIds = types.Select(t => (string)t.GetType().GetProperty("id")!.GetValue(t)!).ToHashSet();
var json = JsonSerializer.Serialize(new
{
    generatedAt = DateTime.UtcNow.ToString("o"),
    commit = Environment.GetEnvironmentVariable("GITHUB_SHA") ?? "",
    repo = Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") ?? "",
    sourceRoot = (args.Length > 0 ? args[0] : "Assets/Scripts").Replace('\\', '/').TrimEnd('/'),
    // The commit that last changed the code; "new" means new in that commit.
    change = new
    {
        sha = Environment.GetEnvironmentVariable("CHANGE_SHA") ?? "",
        message = Environment.GetEnvironmentVariable("CHANGE_MSG") ?? "",
        date = Environment.GetEnvironmentVariable("CHANGE_DATE") ?? "",
        compared = previousDir != null,
    },
    types,
    // the site refuses to load if any link points at a type it has no box for
    edges = edges.Where(e => typeIds.Contains(e.Key.from) && typeIds.Contains(e.Key.to)).Select(e => new { from = e.Key.from, to = e.Key.to, kind = e.Key.kind, count = e.Value }),
    flows = flows.Select(f => f.entry),
}, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
File.WriteAllText(outputPath, json);
Console.WriteLine($"codemap: {types.Count} types, {edges.Count} links -> {outputPath}");
return 0;

void AddFlow(BaseMethodDeclarationSyntax method, IMethodSymbol symbol, SemanticModel model,
    string typeId, string name, string file, string summary)
{
    var tag = Documentation(symbol)?.Descendants().FirstOrDefault(e => e.Name.LocalName is "flow" or "akış");
    var steps = ReadSteps(method.Body);
    if (tag == null && !HasMarked(steps)) return;
    flows.Add((symbol, new
    {
        id = FlowId(symbol), title = tag?.Value.Trim() ?? name, typeId, method = name, file,
        line = Line(method), summary, listed = tag != null, steps,
    }));

    List<FlowStep> ReadSteps(StatementSyntax root)
    {
        var result = new List<FlowStep>();
        if (root != null) Visit(root, result);
        return result;
    }

    IMethodSymbol[] Targets(SyntaxNode node) => node.DescendantNodesAndSelf(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
        .OfType<InvocationExpressionSyntax>()
        .OrderBy(i => i.Span.End)
        .Select(i => model.GetSymbolInfo(i))
        .Select(info => info.Symbol ?? info.CandidateSymbols.FirstOrDefault())
        .OfType<IMethodSymbol>()
        .Select(m => m.ReducedFrom ?? m).ToArray();

    // Our own methods a step runs, as "Type.Member" keys, so the page can show their descriptions.
    string[] Uses(IMethodSymbol[] targets)
    {
        var keys = targets.Where(m => IsOurs(m.ContainingType))
            .Select(m => $"{Id(m.ContainingType)}.{(m.MethodKind == MethodKind.Constructor ? m.ContainingType.Name : m.Name)}")
            .Distinct().ToArray();
        return keys.Length > 0 ? keys : null;
    }

    void Visit(SyntaxNode node, List<FlowStep> result)
    {
        if (node is LocalFunctionStatementSyntax or ExpressionSyntax) return;
        if (node is StatementSyntax statement)
        {
            var marker = FlowMarker(statement);
            if (marker != null)
            {
                var label = marker.Groups[2].Value.Trim();
                var note = marker.Groups[3].Value.Trim();
                var line = Line(statement);
                var loopBody = statement switch
                {
                    ForStatementSyntax f => f.Statement,
                    CommonForEachStatementSyntax f => f.Statement,
                    WhileStatementSyntax w => w.Statement,
                    _ => null,
                };
                switch (marker.Groups[1].Value)
                {
                    case "ask" or "soru" when statement is IfStatementSyntax question:
                        result.Add(new("ask", label, note, line)
                        {
                            yes = ReadSteps(question.Statement), no = ReadSteps(question.Else?.Statement),
                            uses = Uses(Targets(question.Condition)),
                        });
                        return;
                    case "loop" or "tekrar" when loopBody != null:
                        result.Add(new("loop", label, note, line) { body = ReadSteps(loopBody) });
                        return;
                    case "":
                        var targets = Targets(statement);
                        var step = new FlowStep("do", label, note, line) { uses = Uses(targets) };
                        result.Add(step);
                        if (targets.Length > 0) flowCalls.Add((step, targets));
                        AddTransfer(statement, result);
                        return;
                }
            }
            AddTransfer(statement, result);
            // Unmarked ifs and loops still show, as draft boxes named from the code itself.
            if (statement is IfStatementSyntax plain)
            {
                var yes = ReadSteps(plain.Statement);
                var no = ReadSteps(plain.Else?.Statement);
                if (yes.Count + no.Count > 0)
                    result.Add(new("ask", Readable(plain.Condition) + "?", "", Line(statement))
                        { yes = yes, no = no, draft = true, uses = Uses(Targets(plain.Condition)) });
                return;
            }
            var (loopLabel, plainBody) = statement switch
            {
                CommonForEachStatementSyntax f => ($"Each {Readable(f is ForEachStatementSyntax e ? e.Identifier.Text : "item")} in {Readable(f.Expression)}", f.Statement),
                ForStatementSyntax f => (f.Condition == null ? "Repeat" : $"Repeat while {Readable(f.Condition)}", f.Statement),
                WhileStatementSyntax w => ($"While {Readable(w.Condition)}", w.Statement),
                DoStatementSyntax d => ($"Repeat while {Readable(d.Condition)}", d.Statement),
                _ => (null, null),
            };
            if (plainBody != null)
            {
                var body = ReadSteps(plainBody);
                if (body.Count > 0) result.Add(new("loop", loopLabel, "", Line(statement)) { body = body, draft = true });
                return;
            }
        }
        foreach (var child in node.ChildNodes()) Visit(child, result);
    }
}

static bool HasMarked(List<FlowStep> steps) => steps != null && steps.Any(s =>
    (s.kind is "do" or "ask" or "loop" && s.draft != true) || HasMarked(s.yes) || HasMarked(s.no) || HasMarked(s.body));

// Code turned into words for a draft box: hasTarget != hadTarget -> "Has Target ≠ Had Target".
static string Readable(object code)
{
    var text = Regex.Replace(code.ToString(), @"\s+", " ").Replace("this.", "");
    foreach (var (op, word) in new[] { ("&&", " and "), ("||", " or "), ("!=", " ≠ "), ("==", " = "), (">=", " ≥ "), ("<=", " ≤ "), ("=>", " → ") })
        text = text.Replace(op, word);
    text = Regex.Replace(text, @"!(?=\S)", "not ");
    text = Regex.Replace(text, @"\b[A-Za-z_][A-Za-z0-9_]*\b", m =>
    {
        var word = m.Value.TrimStart('_');
        if (word.StartsWith("m_")) word = word[2..];
        if (word is "and" or "or" or "not" or "is" or "in" or "new" or "var" or "true" or "false" or "default") return word;
        if (word == "null") return "nothing";
        word = Regex.Replace(word, @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|_", " ");
        return word.Length == 0 ? m.Value : char.ToUpperInvariant(word[0]) + word[1..];
    });
    text = Regex.Replace(Regex.Replace(text, @"\s*(?<![0-9])\.(?![0-9])\s*", " › "), @"\s+", " ").Trim();
    return text.Length > 70 ? text[..69] + "…" : text;
}

Match FlowMarker(StatementSyntax statement)
{
    var source = statement.SyntaxTree.GetText();
    // An else-if's comment sits above the "else".
    SyntaxNode anchor = statement.Parent is ElseClauseSyntax elseClause ? elseClause : statement;
    var previousLine = source.Lines.GetLineFromPosition(anchor.SpanStart).LineNumber - 1;
    foreach (var trivia in anchor.GetLeadingTrivia().Reverse())
    {
        if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)) continue;
        var line = source.Lines.GetLineFromPosition(trivia.SpanStart);
        if (line.LineNumber != previousLine) break;
        if (!string.IsNullOrWhiteSpace(source.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(line.Start, trivia.SpanStart))))
            break;
        var marker = flowMarker.Match(trivia.ToString());
        if (marker.Success && !string.IsNullOrWhiteSpace(marker.Groups[2].Value)) return marker;
    }
    return null;
}

static void AddTransfer(StatementSyntax statement, List<FlowStep> steps)
{
    switch (statement)
    {
        case ReturnStatementSyntax: steps.Add(new("end", "Ends here", "", Line(statement))); break;
        case ContinueStatementSyntax: steps.Add(new("next", "Skip to next", "", Line(statement))); break;
        case BreakStatementSyntax when statement.Ancestors().FirstOrDefault(a => a is SwitchSectionSyntax or ForStatementSyntax
            or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax) is not SwitchSectionSyntax:
            steps.Add(new("break", "Leave the loop", "", Line(statement))); break;
    }
}

static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

static string FlowId(IMethodSymbol symbol) => MemberKey(Id(symbol.ContainingType),
    symbol.MethodKind == MethodKind.Constructor ? symbol.ContainingType.Name : symbol.Name, symbol.Parameters.Length);

// Records one reference from a member body: calls, property/field reads, type mentions, AddComponent<T>/new T().
void Collect(SyntaxNode node, SemanticModel model, string typeId, SortedSet<string> refs)
{
    if (node is GenericNameSyntax g && g.Identifier.Text == "AddComponent")
    {
        foreach (var arg in g.TypeArgumentList.Arguments)
            if (model.GetTypeInfo(arg).Type is INamedTypeSymbol t && IsOurs(t))
            {
                Edge(typeId, Id(t), "creates");
                refs.Add(Id(t));
            }
        return;
    }
    if (node is ObjectCreationExpressionSyntax oc && model.GetTypeInfo(oc).Type is INamedTypeSymbol created && IsOurs(created))
    {
        if (Id(created) != typeId) Edge(typeId, Id(created), "creates");
        refs.Add(Id(created));
        return;
    }
    if (node is not SimpleNameSyntax name) return;

    var info = model.GetSymbolInfo(name);
    var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
    switch (symbol)
    {
        case IMethodSymbol ms when ms.MethodKind is MethodKind.Ordinary or MethodKind.ReducedExtension:
        case IPropertySymbol:
        case IFieldSymbol:
            var owner = symbol.ContainingType;
            if (owner == null || !IsOurs(owner)) return;
            var target = symbol is IMethodSymbol { ReducedFrom: { } r } ? r : symbol;
            refs.Add($"{Id(owner)}.{target.Name}");
            if (Id(owner) != typeId)
                Edge(typeId, Id(owner), symbol is IMethodSymbol ? "calls" : "uses");
            break;
        case INamedTypeSymbol t when IsOurs(t) && Id(t) != typeId:
            Edge(typeId, Id(t), "uses");
            break;
    }
}

// Calls to our own methods in the order they run (inner calls before the call that uses their result),
// flagged when they only run sometimes (if/switch/?:/&&/?.), repeat (loops) or run later (lambdas).
List<object> Calls(MemberDeclarationSyntax member, SemanticModel model)
{
    var list = new List<object>();
    foreach (var inv in member.DescendantNodes().OfType<InvocationExpressionSyntax>().OrderBy(i => i.Span.End))
    {
        var info = model.GetSymbolInfo(inv);
        if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is not IMethodSymbol ms) continue;
        var target = ms.ReducedFrom ?? ms;
        var owner = target.ContainingType;
        if (owner == null || !IsOurs(owner) || target.MethodKind != MethodKind.Ordinary) continue;

        bool cond = false, loop = false, later = false;
        SyntaxNode child = inv;
        for (var p = inv.Parent; p != null && p != member; child = p, p = p.Parent)
        {
            switch (p)
            {
                case IfStatementSyntax i when child != i.Condition:
                case ElseClauseSyntax:
                case SwitchSectionSyntax:
                case SwitchExpressionArmSyntax:
                case CatchClauseSyntax:
                case ConditionalExpressionSyntax c when child != c.Condition:
                case ConditionalAccessExpressionSyntax ca when child == ca.WhenNotNull:
                case BinaryExpressionSyntax b when child == b.Right && (b.IsKind(SyntaxKind.LogicalAndExpression)
                    || b.IsKind(SyntaxKind.LogicalOrExpression) || b.IsKind(SyntaxKind.CoalesceExpression)):
                    cond = true;
                    break;
                case ForStatementSyntax:
                case ForEachStatementSyntax:
                case WhileStatementSyntax:
                case DoStatementSyntax:
                    loop = true;
                    break;
                case AnonymousFunctionExpressionSyntax:
                case LocalFunctionStatementSyntax:
                    later = true;
                    break;
            }
        }
        list.Add(new { to = $"{Id(owner)}.{target.Name}", cond, loop, later, line = inv.GetLocation().GetLineSpan().StartLinePosition.Line + 1 });
    }
    return list;
}

static string MemberKey(string typeId, string name, int parameterCount) => $"{typeId}.{name}/{parameterCount}";

// Class and member names of an older copy of the code, read from syntax alone (no compile needed).
static (HashSet<string> types, HashSet<string> members) SyntaxKeys(string dir, CSharpParseOptions options)
{
    var typeKeys = new HashSet<string>();
    var memberKeys = new HashSet<string>();
    foreach (var path in Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories))
    {
        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(path), options).GetRoot();
        foreach (var decl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
        {
            var parts = new List<string>();
            for (SyntaxNode n = decl; n != null; n = n.Parent)
            {
                if (n is BaseTypeDeclarationSyntax t)
                    parts.Insert(0, t.Identifier.Text + ((t as TypeDeclarationSyntax)?.TypeParameterList?.ToString() ?? ""));
                else if (n is BaseNamespaceDeclarationSyntax ns)
                    parts.Insert(0, ns.Name.ToString());
            }
            var id = string.Join(".", parts);
            typeKeys.Add(id);
            IEnumerable<MemberDeclarationSyntax> members = decl switch
            {
                TypeDeclarationSyntax t => t.Members,
                EnumDeclarationSyntax e => e.Members,
                _ => Enumerable.Empty<MemberDeclarationSyntax>()
            };
            foreach (var m in members)
            {
                switch (m)
                {
                    case MethodDeclarationSyntax md: memberKeys.Add(MemberKey(id, md.Identifier.Text, md.ParameterList.Parameters.Count)); break;
                    case ConstructorDeclarationSyntax cd: memberKeys.Add(MemberKey(id, decl.Identifier.Text, cd.ParameterList.Parameters.Count)); break;
                    case PropertyDeclarationSyntax pd: memberKeys.Add(MemberKey(id, pd.Identifier.Text, -1)); break;
                    case EventDeclarationSyntax ed: memberKeys.Add(MemberKey(id, ed.Identifier.Text, -1)); break;
                    case EnumMemberDeclarationSyntax em: memberKeys.Add(MemberKey(id, em.Identifier.Text, -1)); break;
                    case BaseFieldDeclarationSyntax fd:
                        foreach (var v in fd.Declaration.Variables) memberKeys.Add(MemberKey(id, v.Identifier.Text, -1));
                        break;
                }
            }
        }
    }
    return (typeKeys, memberKeys);
}

void Edge(string from, string to, string kind)
{
    var key = (from, to, kind);
    edges[key] = edges.GetValueOrDefault(key) + 1;
}

static IEnumerable<ISymbol> DeclaredSymbols(MemberDeclarationSyntax m, SemanticModel model) => m switch
{
    BaseFieldDeclarationSyntax f => f.Declaration.Variables.Select(v => model.GetDeclaredSymbol(v)).Where(s => s != null)!,
    _ => new[] { model.GetDeclaredSymbol(m) }.Where(s => s != null)!
};

static string Kind(ISymbol s) => s switch
{
    IMethodSymbol { MethodKind: MethodKind.Constructor } => "constructor",
    IMethodSymbol { MethodKind: MethodKind.Ordinary } => "method",
    IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion } => "method",
    IPropertySymbol => "property",
    IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } => "enumMember",
    IFieldSymbol f => f.IsConst ? "constant" : "field",
    IEventSymbol => "event",
    _ => null
};

static string Signature(ISymbol s) => s.ToDisplayString(new SymbolDisplayFormat(
    typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
    genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
    memberOptions: SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeType,
    parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName
        | SymbolDisplayParameterOptions.IncludeDefaultValue | SymbolDisplayParameterOptions.IncludeParamsRefOut,
    miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
        | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));

static XElement Documentation(ISymbol s)
{
    var xml = s.GetDocumentationCommentXml();
    if (string.IsNullOrWhiteSpace(xml)) return null;
    try
    {
        return XElement.Parse(xml);
    }
    catch (System.Xml.XmlException)
    {
        return null;
    }
}

static string Summary(ISymbol s)
{
    var summary = Documentation(s)?.Element("summary");
    if (summary == null) return "";
    summary.Descendants().Where(e => e.Name.LocalName is "flow" or "akış").Remove();
    var text = string.Concat(summary.Nodes().Select(n => n is XElement e
        ? (string)e.Attribute("cref") ?? (string)e.Attribute("name") ?? e.Value
        : n.ToString()));
    return Regex.Replace(System.Net.WebUtility.HtmlDecode(text), @"\s+", " ").Trim();
}

static IEnumerable<INamedTypeSymbol> TypeAndArgs(ITypeSymbol t) => t switch
{
    IArrayTypeSymbol a => TypeAndArgs(a.ElementType),
    INamedTypeSymbol n => new[] { n.OriginalDefinition }.Concat(n.TypeArguments.SelectMany(TypeAndArgs)),
    _ => Enumerable.Empty<INamedTypeSymbol>()
};

// a tuple's location is its (A, B) syntax in our code, but it is not one of our types
bool IsOurs(ITypeSymbol t) => t is not INamedTypeSymbol { IsTupleType: true } && t.Locations.Any(l => l.IsInSource && l.SourceTree != unityStub);

static string Id(ITypeSymbol t) => t.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);

sealed record FlowStep(string kind, string label, string note, int line)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[] calls { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[] uses { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FlowStep> yes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FlowStep> no { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FlowStep> body { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? draft { get; init; }
}
