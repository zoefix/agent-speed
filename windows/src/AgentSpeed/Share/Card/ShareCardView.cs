using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using AgentSpeed.Presentation.Share;

namespace AgentSpeed.Share.Card;

/// <summary>
/// The card as the window shows it (SHARE 7): the exported picture scaled to fit (at most 125 %), with rounded corners;
/// it asks for exactly the space the scaled card takes so the window can center it and cast its shadow.
/// </summary>
internal sealed class ShareCardView : FrameworkElement
{
    public const double MaxScale = 1.25;
    private const double CornerRadius = 14;

    private Drawing? _card;

    public ShareCardView()
    {
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
        SnapsToDevicePixels = false;
    }

    public Drawing? Card
    {
        get => _card;
        set
        {
            _card = value;
            InvalidateVisual();
        }
    }

    public double Scale { get; private set; } = 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? ShareCardLayout.Width : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? ShareCardLayout.Height : availableSize.Height;
        Scale = Math.Max(0.1, Math.Min(MaxScale, Math.Min(width / ShareCardLayout.Width, height / ShareCardLayout.Height)));
        return new Size(ShareCardLayout.Width * Scale, ShareCardLayout.Height * Scale);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Scale = Math.Max(0.1, Math.Min(MaxScale, Math.Min(finalSize.Width / ShareCardLayout.Width, finalSize.Height / ShareCardLayout.Height)));
        return finalSize;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (_card is null)
        {
            return;
        }

        var width = ShareCardLayout.Width * Scale;
        var height = ShareCardLayout.Height * Scale;
        var origin = new Point((ActualWidth - width) / 2, (ActualHeight - height) / 2);
        drawingContext.PushClip(ShareCardShapes.ContinuousRectangle(new Rect(origin, new Size(width, height)), CornerRadius * Scale));
        drawingContext.PushTransform(new MatrixTransform(Scale, 0, 0, Scale, origin.X, origin.Y));
        drawingContext.DrawDrawing(_card);
        drawingContext.Pop();
        drawingContext.Pop();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ImagePeer(this);

    private sealed class ImagePeer(ShareCardView owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

        protected override string GetClassNameCore() => nameof(ShareCardView);
    }
}
