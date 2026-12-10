using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using PixelWizard.AI;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Interfaces;
using Xunit;

namespace PixelWizard.Tests.Architecture;

/// <summary>
/// ADR-002 B5: the AI layer can never reach input injection or the clipboard. These tests fail the build
/// if that boundary is crossed. They never rely on a code review noticing a new reference.
/// </summary>
public class AiBoundaryTests
{
    private static readonly string[] ForbiddenWords = { "Input", "Mouse", "Keyboard", "Clipboard" };
    private static readonly string[] ForbiddenNamespaces = { "System.Windows.Forms", "System.Windows.Input", "Avalonia.Input" };

    private static readonly Assembly AiAssembly = typeof(OpenAiCompatibleProvider).Assembly;
    private static readonly Assembly CoreAssembly = typeof(AiConsent).Assembly;

    // ---------------------------------------------------------------- name rules

    internal static bool IsForbiddenName(string? name) =>
        name != null && ForbiddenWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

    internal static bool IsForbiddenNamespace(string? ns) =>
        !string.IsNullOrEmpty(ns) && ForbiddenNamespaces.Any(n => ns.StartsWith(n, StringComparison.Ordinal));

    // ---------------------------------------------------------------- (a)+(b) metadata scan

    internal static List<string> ScanMetadata(string dllPath)
    {
        var problems = new List<string>();
        using var stream = File.OpenRead(dllPath);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();

        string TypeRefName(TypeReference t) =>
            (md.GetString(t.Namespace) is { Length: > 0 } ns ? ns + "." : "") + md.GetString(t.Name);

        foreach (var h in md.TypeReferences)
        {
            var t = md.GetTypeReference(h);
            var name = md.GetString(t.Name);
            var ns = md.GetString(t.Namespace);
            if (IsForbiddenName(name) || IsForbiddenNamespace(ns))
                problems.Add($"TypeReference {TypeRefName(t)}");
        }

        foreach (var h in md.MemberReferences)
        {
            var m = md.GetMemberReference(h);
            var name = md.GetString(m.Name);
            if (IsForbiddenName(name)) problems.Add($"MemberReference name {name}");
            if (m.Parent.Kind == HandleKind.TypeReference)
            {
                var parent = md.GetTypeReference((TypeReferenceHandle)m.Parent);
                if (IsForbiddenName(md.GetString(parent.Name)) || IsForbiddenNamespace(md.GetString(parent.Namespace)))
                    problems.Add($"MemberReference {name} on {TypeRefName(parent)}");
            }
        }

        // Names declared in the assembly itself.
        foreach (var h in md.TypeDefinitions)
        {
            var t = md.GetTypeDefinition(h);
            var tn = md.GetString(t.Name);
            if (IsForbiddenName(tn)) problems.Add($"declared type {tn}");
            foreach (var mh in t.GetMethods())
            {
                var n = md.GetString(md.GetMethodDefinition(mh).Name);
                if (IsForbiddenName(n)) problems.Add($"declared method {tn}.{n}");
            }
            foreach (var fh in t.GetFields())
            {
                var n = md.GetString(md.GetFieldDefinition(fh).Name);
                if (IsForbiddenName(n)) problems.Add($"declared field {tn}.{n}");
            }
            foreach (var ph in t.GetProperties())
            {
                var n = md.GetString(md.GetPropertyDefinition(ph).Name);
                if (IsForbiddenName(n)) problems.Add($"declared property {tn}.{n}");
            }
            foreach (var eh in t.GetEvents())
            {
                var n = md.GetString(md.GetEventDefinition(eh).Name);
                if (IsForbiddenName(n)) problems.Add($"declared event {tn}.{n}");
            }
        }
        return problems;
    }

    [Fact]
    public void AiAssembly_ReferencesOnlyBclAndCore()
    {
        var refs = AiAssembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        var offenders = refs.Where(n =>
            !(n == "mscorlib" || n == "netstandard" || n == "System" || n.StartsWith("System.", StringComparison.Ordinal) ||
              n == "PixelWizard.Core")).ToList();
        Assert.True(offenders.Count == 0, "PixelWizard.AI references: " + string.Join(", ", offenders));
        Assert.Contains("PixelWizard.Core", refs);

        string[] banned = { "PixelWizard.Session", "PixelWizard.Protocol", "PixelWizard.Transport", "PixelWizard.Media",
                            "PixelWizard.WindowsHost", "PixelWizard.MacHost", "PixelWizard.LinuxHost", "Avalonia", "System.Windows.Forms" };
        foreach (var r in refs)
            Assert.DoesNotContain(banned, b => r.StartsWith(b, StringComparison.Ordinal));
    }

    [Fact]
    public void AiAssembly_Metadata_HasNoInputOrClipboardReferencesOrNames()
    {
        var problems = ScanMetadata(AiAssembly.Location);
        Assert.True(problems.Count == 0, "AI metadata crosses the input boundary:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void MetadataScanner_FlagsAssemblyThatReferencesInputInjector()
    {
        // This test assembly deliberately references IInputInjector (see FixtureReferencesInjector).
        var problems = ScanMetadata(typeof(AiBoundaryTests).Assembly.Location);
        Assert.Contains(problems, p => p.Contains("IInputInjector"));
    }

    // ---------------------------------------------------------------- (c) signature check

    private static IEnumerable<Type> Unwrap(Type t)
    {
        var stack = new Stack<Type>();
        stack.Push(t);
        while (stack.Count > 0)
        {
            var c = stack.Pop();
            if (c.HasElementType) { stack.Push(c.GetElementType()!); continue; }   // arrays, byref, pointers
            if (c.IsGenericType) foreach (var a in c.GetGenericArguments()) stack.Push(a); // Task<>, IReadOnlyList<>, Nullable<>, ...
            yield return c;
        }
    }

    internal static bool IsForbiddenType(Type t) =>
        t == typeof(IInputInjector) ||
        IsForbiddenName(t.Name) || IsForbiddenNamespace(t.Namespace);

    private const BindingFlags AllDeclared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>Signature types reachable from <paramref name="root"/>, following only PixelWizard.* types.</summary>
    internal static List<string> CheckSignatures(Type root)
    {
        var problems = new List<string>();
        var seen = new HashSet<Type>();
        var queue = new Queue<Type>();
        queue.Enqueue(root);

        void Visit(Type declaring, string where, Type t)
        {
            foreach (var u in Unwrap(t))
            {
                if (IsForbiddenType(u)) problems.Add($"{declaring.FullName} {where}: {u.FullName}");
                if (u.Assembly.GetName().Name!.StartsWith("PixelWizard.", StringComparison.Ordinal) && seen.Add(u))
                    queue.Enqueue(u);
            }
        }

        seen.Add(root);
        while (queue.Count > 0)
        {
            var type = queue.Dequeue();
            if (type.IsGenericParameter) continue;
            Visit(type, "base", type.BaseType ?? typeof(object));
            foreach (var i in type.GetInterfaces()) Visit(type, "interface", i);
            foreach (var f in type.GetFields(AllDeclared)) Visit(type, "field " + f.Name, f.FieldType);
            foreach (var p in type.GetProperties(AllDeclared)) Visit(type, "property " + p.Name, p.PropertyType);
            foreach (var e in type.GetEvents(AllDeclared)) Visit(type, "event " + e.Name, e.EventHandlerType!);
            foreach (var c in type.GetConstructors(AllDeclared))
                foreach (var prm in c.GetParameters()) Visit(type, "ctor param " + prm.Name, prm.ParameterType);
            foreach (var m in type.GetMethods(AllDeclared))
            {
                Visit(type, "method " + m.Name + " return", m.ReturnType);
                foreach (var prm in m.GetParameters()) Visit(type, $"method {m.Name} param {prm.Name}", prm.ParameterType);
            }
        }
        return problems;
    }

    [Fact]
    public void CoreAiNamespace_Signatures_NeverReachInputTypes()
    {
        var types = CoreAssembly.GetTypes().Where(t => t.Namespace == "PixelWizard.Core.Ai").ToList();
        Assert.NotEmpty(types);
        var problems = types.SelectMany(CheckSignatures).Distinct().ToList();
        Assert.True(problems.Count == 0, "Core.Ai signatures reach input types:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void AiAssembly_PublicTypes_Signatures_NeverReachInputTypes()
    {
        var types = AiAssembly.GetExportedTypes();
        Assert.NotEmpty(types);
        var problems = types.SelectMany(CheckSignatures).Distinct().ToList();
        Assert.True(problems.Count == 0, "PixelWizard.AI signatures reach input types:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void SignatureChecker_FlagsFixtureThatExposesInjector()
    {
        Assert.NotEmpty(CheckSignatures(typeof(FixtureReferencesInjector)));
    }

    // ---------------------------------------------------------------- (d) session-side AI types (IL scan)

    private static readonly Dictionary<short, OpCode> OpCodes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    /// <summary>Scans a type (and its nested types) for fields, signatures and IL references to input types.</summary>
    internal static List<string> ScanTypeIl(Type root)
    {
        var problems = new List<string>();
        foreach (var type in Flatten(root))
        {
            foreach (var f in type.GetFields(AllDeclared))
                foreach (var u in Unwrap(f.FieldType))
                    if (IsForbiddenType(u)) problems.Add($"{type.FullName} field {f.Name}: {u.FullName}");

            var methods = type.GetMethods(AllDeclared).Cast<MethodBase>().Concat(type.GetConstructors(AllDeclared));
            foreach (var m in methods)
            {
                foreach (var prm in m.GetParameters())
                    foreach (var u in Unwrap(prm.ParameterType))
                        if (IsForbiddenType(u)) problems.Add($"{type.FullName}.{m.Name} param: {u.FullName}");
                if (m is MethodInfo mi)
                    foreach (var u in Unwrap(mi.ReturnType))
                        if (IsForbiddenType(u)) problems.Add($"{type.FullName}.{m.Name} return: {u.FullName}");

                var body = m.GetMethodBody();
                var il = body?.GetILAsByteArray();
                if (il == null) continue;
                var typeArgs = type.IsGenericType ? type.GetGenericArguments() : null;
                var methodArgs = m.IsGenericMethod ? m.GetGenericArguments() : null;
                foreach (var token in MemberTokens(il))
                {
                    MemberInfo? target;
                    try { target = m.Module.ResolveMember(token, typeArgs, methodArgs); }
                    catch (Exception) { continue; }
                    if (target == null) continue;
                    foreach (var why in DescribeForbidden(target))
                        problems.Add($"{type.FullName}.{m.Name} IL: {why}");
                }
            }
        }
        return problems;
    }

    private static IEnumerable<Type> Flatten(Type t)
    {
        yield return t;
        foreach (var n in t.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            foreach (var x in Flatten(n)) yield return x;
    }

    private static IEnumerable<string> DescribeForbidden(MemberInfo target)
    {
        if (target.DeclaringType is { } d)
            foreach (var u in Unwrap(d))
                if (IsForbiddenType(u)) yield return $"{target.Name} declared on {u.FullName}";
        if (target is Type tt)
            foreach (var u in Unwrap(tt))
                if (IsForbiddenType(u)) yield return $"type {u.FullName}";
        if (target is FieldInfo fi)
            foreach (var u in Unwrap(fi.FieldType))
                if (IsForbiddenType(u)) yield return $"field {fi.Name} of type {u.FullName}";
        if (target is MethodBase mb)
        {
            foreach (var p in mb.GetParameters())
                foreach (var u in Unwrap(p.ParameterType))
                    if (IsForbiddenType(u)) yield return $"{mb.Name} param {u.FullName}";
            if (mb is MethodInfo mi)
                foreach (var u in Unwrap(mi.ReturnType))
                    if (IsForbiddenType(u)) yield return $"{mb.Name} returns {u.FullName}";
        }
        if (IsForbiddenName(target.Name)) yield return $"member name {target.Name}";
    }

    /// <summary>The metadata tokens used by call, callvirt, newobj, ldfld, ldsfld, stfld (and related token operands).</summary>
    private static IEnumerable<int> MemberTokens(byte[] il)
    {
        var tokens = new List<int>();
        var i = 0;
        while (i < il.Length)
        {
            short value = il[i++];
            if (value == 0xFE) value = (short)(0xFE00 | il[i++]);
            if (!OpCodes.TryGetValue(value, out var op)) break;
            switch (op.OperandType)
            {
                case OperandType.InlineMethod:
                case OperandType.InlineField:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                    tokens.Add(BitConverter.ToInt32(il, i));
                    i += 4;
                    break;
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar: i += 1; break;
                case OperandType.InlineVar: i += 2; break;
                case OperandType.InlineI8:
                case OperandType.InlineR: i += 8; break;
                case OperandType.InlineSwitch:
                    var n = BitConverter.ToInt32(il, i);
                    i += 4 + 4 * n;
                    break;
                default: i += 4; break; // InlineI, InlineString, InlineSig, InlineBrTarget, ShortInlineR
            }
        }
        return tokens;
    }

    // "Ai" as a word anywhere in a top-level type name: AiLog, HostAiEndpoint, ViewerAiEndpoint, HostAiContextPublisher.
    private static readonly System.Text.RegularExpressions.Regex AiWord = new(@"(^|[a-z])Ai([A-Z]|$)");

    private static bool IsSessionAiType(Type t) => t.DeclaringType == null && AiWord.IsMatch(t.Name);

    [Fact]
    public void SessionAiTypes_CoverEveryKnownAiHandler()
    {
        // Guards the predicate itself: if a rename made one of these escape the scan, this fails.
        var names = Assembly.Load("PixelWizard.Session").GetTypes().Where(IsSessionAiType).Select(t => t.Name).ToHashSet();
        foreach (var expected in new[] { "AiLog", "HostAiEndpoint", "ViewerAiEndpoint", "HostAiContextPublisher" })
            Assert.Contains(expected, names);
    }

    [Fact]
    public void SessionAiTypes_NeverReferenceInputInjectorOrClipboard()
    {
        // Matches by name, so AI types added to Session later are covered as soon as they exist.
        var session = Assembly.Load("PixelWizard.Session");
        var types = session.GetTypes().Where(IsSessionAiType).ToList();
        var problems = types.SelectMany(ScanTypeIl).Distinct().ToList();
        Assert.True(problems.Count == 0,
            $"Session AI types ({string.Join(", ", types.Select(t => t.Name))}) reach input types:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void IlScanner_FlagsFixtureThatCallsInjector()
    {
        var problems = ScanTypeIl(typeof(FixtureReferencesInjector));
        Assert.Contains(problems, p => p.Contains("IInputInjector"));
        Assert.Contains(problems, p => p.Contains("IL:") && p.Contains("MoveMouse"));
    }

    [Fact]
    public void IlScanner_DoesNotFlagCleanType()
    {
        Assert.Empty(ScanTypeIl(typeof(CopilotService)));
        Assert.Empty(ScanTypeIl(typeof(OpenAiCompatibleProvider)));
    }

    // Deliberately violates the boundary so the scanners above are proven to detect it. It is not production code.
    internal sealed class FixtureReferencesInjector
    {
        private readonly IInputInjector _injector;
        public FixtureReferencesInjector(IInputInjector injector) => _injector = injector;
        public void Poke() => _injector.MoveMouse(1, 2);
        public IInputInjector Expose() => _injector;
    }

    // ---------------------------------------------------------------- (e) outputs are plain data

    [Theory]
    [InlineData(typeof(AiSuggestion))]
    [InlineData(typeof(AiSummary))]
    [InlineData(typeof(AiCompletion))]
    public void AiOutputTypes_HaveOnlyPlainDataProperties(Type t)
    {
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
        {
            if (p.Name == "EqualityContract") continue; // compiler-generated record member
            var type = p.PropertyType;
            var inner = Nullable.GetUnderlyingType(type) ?? type;
            var ok = inner == typeof(string) || inner == typeof(Guid) || inner == typeof(DateTimeOffset) || inner.IsPrimitive;
            Assert.True(ok, $"{t.Name}.{p.Name} has non-plain type {type.FullName}");
        }
    }
}
