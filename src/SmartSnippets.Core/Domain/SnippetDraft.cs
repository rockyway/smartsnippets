using SmartSnippets.Core.Settings;

namespace SmartSnippets.Core.Domain;

/// <summary>What an editor submits; <see cref="TagsInput"/> is the raw comma-separated text.</summary>
public sealed record SnippetDraft(string Text, string Label, bool IsLabelCustom, long? FolderId, string TagsInput, bool IsPassword = false, HotkeyGesture? Shortcut = null);
