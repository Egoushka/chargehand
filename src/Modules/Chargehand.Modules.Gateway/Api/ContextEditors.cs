namespace Chargehand.Modules.Gateway.Api;

/// <summary>One context editor per editing path (CE-3): native wire dialect fields, emulated gateway rewrite, or none.
/// The provider definition declares the path through <see cref="ModelCapabilities"/>; no editor branches on a provider name.</summary>
public interface IContextEditor
{
    ContextEditingMode Mode { get; }

    /// <summary>Returns the rewritten request, or null when this plan should leave the body untouched.</summary>
    ContextApplication? Apply(ContextEditPlan plan, byte[] body, ModelCapabilities capabilities);
}

/// <summary>Emits native context-editing fields named by the declared dialect and adds its beta header.</summary>
public sealed class NativeContextEditor : IContextEditor
{
    public static NativeContextEditor Instance { get; } = new();

    public ContextEditingMode Mode => ContextEditingMode.Native;

    public ContextApplication? Apply(ContextEditPlan plan, byte[] body, ModelCapabilities capabilities)
    {
        if (plan.Mode != ContextEditingMode.Native || plan.Dialect is not { } dialect)
            return null;
        if (ContextRequestRewriter.HasField(body, dialect.RequestField))
            return null; // a client-set context_management is never overridden (CE-2)
        if (ContextRequestRewriter.AddNativeEdit(body, dialect, plan) is not { } rewritten)
            return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [dialect.BetaHeaderName] = dialect.BetaHeaderValue };
        return new ContextApplication(ContextEditingMode.Native, rewritten, headers, 0, $"native:{dialect.Strategy}");
    }
}

/// <summary>Rewrites the request's messages for any provider without native editing (CE-3 emulated): old tool results
/// become placeholders that carry their tool_use id and the newest keep stay.</summary>
public sealed class EmulatedContextEditor : IContextEditor
{
    public static EmulatedContextEditor Instance { get; } = new();

    public ContextEditingMode Mode => ContextEditingMode.Gateway;

    public ContextApplication? Apply(ContextEditPlan plan, byte[] body, ModelCapabilities capabilities)
    {
        var field = capabilities.NativeContextEditing?.RequestField ?? "context_management";
        if (ContextRequestRewriter.HasField(body, field))
            return null;
        var (fallbackBody, cleared) = ContextRequestRewriter.ClearOldToolResults(body, plan.KeepToolUses, plan.ClearToolInputs, plan.ExcludeTools);
        if (cleared == 0)
            return null;
        return new ContextApplication(ContextEditingMode.Gateway, fallbackBody, new Dictionary<string, string>(), cleared, $"gateway:cleared={cleared}");
    }
}

/// <summary>No editing path declared: the request passes through untouched.</summary>
public sealed class NoContextEditor : IContextEditor
{
    public static NoContextEditor Instance { get; } = new();

    public ContextEditingMode Mode => ContextEditingMode.None;

    public ContextApplication? Apply(ContextEditPlan plan, byte[] body, ModelCapabilities capabilities) => null;
}

/// <summary>Selects the editor for an editing mode; adding a dialect is data in <see cref="ModelCapabilities"/>, not a new branch here.</summary>
public static class ContextEditors
{
    public static IContextEditor For(ContextEditingMode mode) => mode switch
    {
        ContextEditingMode.Native => NativeContextEditor.Instance,
        ContextEditingMode.Gateway => EmulatedContextEditor.Instance,
        _ => NoContextEditor.Instance,
    };
}
