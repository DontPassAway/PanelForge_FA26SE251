using PanelForge.Domain.Entities.Content;

namespace PanelForge.Domain.Entities.Platform;

public sealed class TranslationProviderFlag
{
    public TranslationProvider Provider { get; private init; }
    public bool Enabled { get; private set; }

    private TranslationProviderFlag() { }

    public static TranslationProviderFlag Create(TranslationProvider provider, bool enabled) =>
        new() { Provider = provider, Enabled = enabled };

    public void SetEnabled(bool enabled) => Enabled = enabled;
}
