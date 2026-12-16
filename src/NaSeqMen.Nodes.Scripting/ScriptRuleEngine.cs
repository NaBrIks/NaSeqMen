// SPDX-License-Identifier: MIT
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using NaSeqMen.Core.Messages;

namespace NaSeqMen.Nodes.Scripting;

/// <summary>
/// Compiles and hot-swaps Unity-style user rule classes (or top-level scripts) via Roslyn.
/// Keeps the last valid compiled runner active if a new edit fails to compile.
/// </summary>
public sealed partial class ScriptRuleEngine<TBehavior> where TBehavior : class, IScriptBehavior<TBehavior>
{
    private static readonly ScriptOptions RuleScriptOptions = BuildScriptOptions();

    private readonly string _defaultScript;
    private readonly Lock _compileLock = new();
    private ScriptRunner<object?> _runner;
    private string _activeCode;

    public ScriptRuleEngine(string defaultScript)
    {
        _defaultScript = defaultScript;
        var (runner, error) = CompileCore(defaultScript, CancellationToken.None);
        _runner = runner ?? throw new InvalidOperationException($"Default rule script failed to compile: {error}");
        _activeCode = Normalize(defaultScript);
    }

    public string DefaultScript => _defaultScript;
    public string ActiveCode { get { lock (_compileLock) return _activeCode; } }
    public string? LastCompileError { get; private set; }

    public bool TryUpdateScript(string? code, out string? compileError, CancellationToken cancellationToken = default)
    {
        var effective = string.IsNullOrWhiteSpace(code) ? _defaultScript : code;
        var normalized = Normalize(effective);

        lock (_compileLock)
        {
            if (string.Equals(_activeCode, normalized, StringComparison.Ordinal))
            {
                LastCompileError = null;
                compileError = null;
                return true;
            }

            var (runner, error) = CompileCore(effective, cancellationToken);
            if (runner is null)
            {
                LastCompileError = error;
                compileError = error;
                return false;
            }

            _runner = runner;
            _activeCode = normalized;
            LastCompileError = null;
            compileError = null;
            return true;
        }
    }

    public Task EvaluateAsync(TBehavior behavior, CancellationToken cancellationToken = default)
    {
        ScriptRunner<object?> runner;
        lock (_compileLock)
        {
            runner = _runner;
        }

        return runner(behavior, cancellationToken);
    }

    private static (ScriptRunner<object?>? Runner, string? Error) CompileCore(string code, CancellationToken cancellationToken)
    {
        try
        {
            var prepared = PrepareScript(code);
            var script = CSharpScript.Create<object?>(prepared, RuleScriptOptions, typeof(TBehavior));
            var diagnostics = script.Compile(cancellationToken);
            var errors = diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToList();
            if (errors.Count > 0)
                return (null, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));

            var runner = script.CreateDelegate(cancellationToken);
            return (runner, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (CompilationErrorException ex)
        {
            return (null, string.Join(Environment.NewLine, ex.Diagnostics.Select(d => d.ToString())));
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    internal static string PrepareScript(string code)
    {
        var stripped = StripComments(code);
        var match = ClassDeclRegex().Match(stripped);
        if (!match.Success)
            return code;

        var className = match.Groups["name"].Value;
        return $"{code}\nvar __ruleInstance = new {className}();\n__ruleInstance.BindFrom(Self);\n__ruleInstance.Evaluate();";
    }

    private static string StripComments(string source)
    {
        var withoutBlock = BlockCommentRegex().Replace(source, " ");
        return LineCommentRegex().Replace(withoutBlock, " ");
    }

    private static string Normalize(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    private static ScriptOptions BuildScriptOptions()
    {
        var assemblies = new HashSet<Assembly>();
        void AddIfLocated(Assembly asm)
        {
            if (!string.IsNullOrEmpty(asm.Location))
                assemblies.Add(asm);
        }

        AddIfLocated(typeof(object).Assembly);
        AddIfLocated(typeof(Enumerable).Assembly);
        AddIfLocated(typeof(JsonDocument).Assembly);
        AddIfLocated(typeof(Regex).Assembly);
        AddIfLocated(typeof(FlowMessage).Assembly);
        AddIfLocated(typeof(ChatRuleBehavior).Assembly);
        AddIfLocated(typeof(TBehavior).Assembly);

        foreach (var name in new[] { "System.Runtime", "System.Collections" })
        {
            try
            {
                AddIfLocated(Assembly.Load(name));
            }
            catch
            {
                // Ignore if unavailable in host runtime.
            }
        }

        return ScriptOptions.Default
            .AddReferences(assemblies)
            .AddImports(
                "System",
                "System.Linq",
                "System.Collections.Generic",
                "System.Text",
                "System.Text.Json",
                "System.Text.RegularExpressions",
                "NaSeqMen.Core.Messages",
                "NaSeqMen.Nodes.Scripting");
    }

    [GeneratedRegex(@"(?:^|[\s;{}])(?:public|internal|private|sealed|partial|\s)*class\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*[A-Za-z_][A-Za-z0-9_.]*Behavior\b")]
    private static partial Regex ClassDeclRegex();

    [GeneratedRegex(@"/\*[\s\S]*?\*/")]
    private static partial Regex BlockCommentRegex();

    [GeneratedRegex(@"//[^\r\n]*")]
    private static partial Regex LineCommentRegex();
}
