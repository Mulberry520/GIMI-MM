using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace ModManager;

public sealed class ObjectCardRowPanel : StackPanel
{
    public static readonly DependencyProperty CardsProperty = DependencyProperty.Register(
        nameof(Cards), typeof(IList), typeof(ObjectCardRowPanel),
        new PropertyMetadata(null, (sender, _) => ((ObjectCardRowPanel)sender).UpdateCards()));

    public static readonly DependencyProperty CardTemplateProperty = DependencyProperty.Register(
        nameof(CardTemplate), typeof(DataTemplate), typeof(ObjectCardRowPanel),
        new PropertyMetadata(null, (sender, _) => ((ObjectCardRowPanel)sender).UpdateCards()));

    public IList? Cards
    {
        get => (IList?)GetValue(CardsProperty);
        set => SetValue(CardsProperty, value);
    }

    public DataTemplate? CardTemplate
    {
        get => (DataTemplate?)GetValue(CardTemplateProperty);
        set => SetValue(CardTemplateProperty, value);
    }

    public ObjectCardRowPanel() => Orientation = Orientation.Horizontal;

    private void UpdateCards()
    {
        if (CardTemplate is not { } template)
            return;

        var cards = Cards;
        var count = cards?.Count ?? 0;
        // A recycled row keeps its card controls. Assigning the same template once
        // lets ContentPresenter update the existing bindings for a different card.
        for (var index = 0; index < count; index++)
        {
            if (index == Children.Count)
                Children.Add(new ContentPresenter { ContentTemplate = template });
            var card = (ContentPresenter)Children[index];
            card.Content = cards![index];
            card.Visibility = Visibility.Visible;
        }
        for (var index = count; index < Children.Count; index++)
        {
            var card = (ContentPresenter)Children[index];
            card.Content = null;
            card.Visibility = Visibility.Collapsed;
        }
    }
}
