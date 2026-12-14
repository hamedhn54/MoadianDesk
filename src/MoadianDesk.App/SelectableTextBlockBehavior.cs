using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;

namespace MoadianDesk.App;

internal static class SelectableTextBlockBehavior
{
    private static readonly ConditionalWeakTable<TextBlock, TextEditorWrapper> Editors = new();
    private static readonly Type? TextEditorType = ResolveType("System.Windows.Documents.TextEditor, PresentationFramework");
    private static readonly Type? TextContainerType = ResolveType("System.Windows.Documents.ITextContainer, PresentationFramework");
    private static readonly PropertyInfo? TextContainerProperty = typeof(TextBlock).GetProperty("TextContainer", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly PropertyInfo? ContainerTextViewProperty = TextContainerType?.GetProperty("TextView");
    private static readonly PropertyInfo? EditorReadOnlyProperty = TextEditorType?.GetProperty("IsReadOnly", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly PropertyInfo? EditorTextViewProperty = TextEditorType?.GetProperty("TextView", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo? RegisterCommandHandlersMethod = TextEditorType?.GetMethod(
        "RegisterCommandHandlers",
        BindingFlags.Static | BindingFlags.NonPublic,
        binder: null,
        types: new[] { typeof(Type), typeof(bool), typeof(bool), typeof(bool) },
        modifiers: null);

    private static bool _handlersRegistered;

    public static void Enable(TextBlock textBlock)
    {
        if (Editors.TryGetValue(textBlock, out _))
            return;

        if (TextEditorType is null || TextContainerType is null ||
            TextContainerProperty is null || ContainerTextViewProperty is null ||
            EditorReadOnlyProperty is null || EditorTextViewProperty is null ||
            RegisterCommandHandlersMethod is null)
            return;

        try
        {
            if (!_handlersRegistered)
            {
                RegisterCommandHandlersMethod.Invoke(null, new object[] { typeof(TextBlock), true, true, true });
                _handlersRegistered = true;
            }

            var textContainer = TextContainerProperty.GetValue(textBlock);
            if (textContainer is null)
                return;

            Editors.Add(textBlock, new TextEditorWrapper(textContainer, textBlock));
        }
        catch (TargetInvocationException exception)
        {
            throw new InvalidOperationException("فعال‌سازی انتخاب متن در کنترل متنی انجام نشد.", exception.InnerException ?? exception);
        }
    }

    private static Type? ResolveType(string assemblyQualifiedName) => Type.GetType(assemblyQualifiedName, throwOnError: false);

    private sealed class TextEditorWrapper
    {
        private readonly object _editor;

        public TextEditorWrapper(object textContainer, TextBlock textBlock)
        {
            _editor = Activator.CreateInstance(
                TextEditorType!,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.CreateInstance,
                binder: null,
                args: new[] { textContainer, (object)textBlock, false },
                culture: null) ?? throw new InvalidOperationException("ایجاد ویرایشگر انتخاب متن ناموفق بود.");

            EditorReadOnlyProperty!.SetValue(_editor, true);
            EditorTextViewProperty!.SetValue(_editor, ContainerTextViewProperty!.GetValue(textContainer));
        }
    }
}
