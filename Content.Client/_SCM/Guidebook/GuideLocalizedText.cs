using System.Diagnostics.CodeAnalysis;
using Content.Client.Guidebook.Richtext;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Utility;

namespace Content.Client._SCM.Guidebook;

/// <summary>A plain-text localized paragraph in an otherwise static guidebook document.</summary>
public sealed class GuideLocalizedText : RichTextLabel, IDocumentTag
{
    public bool TryParseTag(Dictionary<string, string> args, [NotNullWhen(true)] out Control? control)
    {
        control = null;
        if (!args.TryGetValue("Key", out var key))
            return false;

        HorizontalExpand = true;
        SetMessage(FormattedMessage.FromUnformatted(Loc.GetString(key)));
        control = this;
        return true;
    }
}
