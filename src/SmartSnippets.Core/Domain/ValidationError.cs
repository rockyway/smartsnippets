namespace SmartSnippets.Core.Domain;

public enum ValidationError
{
    TextRequired,
    LabelRequired,
    FolderNameRequired,
    FolderNameDuplicate,
    FolderNotFound,
    SnippetNotFound,
    ShortcutInvalid,
    ShortcutDuplicate,
}

public static class ValidationErrorMessages
{
    public static string ToMessage(this ValidationError error) => error switch
    {
        ValidationError.TextRequired => "Snippet text cannot be empty.",
        ValidationError.LabelRequired => "Label cannot be empty.",
        ValidationError.FolderNameRequired => "Folder name cannot be empty.",
        ValidationError.FolderNameDuplicate => "A folder with this name already exists.",
        ValidationError.FolderNotFound => "The selected folder no longer exists.",
        ValidationError.SnippetNotFound => "The snippet no longer exists.",
        ValidationError.ShortcutInvalid => "Use Ctrl, Alt or Win with another key. Ctrl+A, C, V, X and Z are reserved.",
        ValidationError.ShortcutDuplicate => "Another snippet already uses this shortcut.",
        _ => "Invalid input.",
    };
}
