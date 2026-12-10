using System.Windows;
using System.Windows.Media;

namespace Rigwise.App;

/// <summary>
/// Um mostrador em meia-lua feito de traços radiais (estilo IQON): os traços da esquerda até à fração
/// <see cref="Percent"/> acendem a azul; o resto fica apagado. Só desenha os traços — o número, a unidade
/// e o rótulo são TextBlocks por cima, no HwCardTemplate. Redesenha-se sozinho quando o tamanho ou o valor muda.
/// </summary>
public sealed class TickGauge : FrameworkElement
{
    const int TickCount = 44;     // nº de traços na meia-lua
    const double TickWidth = 3.0;
    const double TickLength = 15.0;
    const double EdgePad = 6.0;

    public static readonly DependencyProperty PercentProperty = DependencyProperty.Register(
        nameof(Percent), typeof(double), typeof(TickGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>0–100: quantos traços acendem, da esquerda para a direita.</summary>
    public double Percent { get => (double)GetValue(PercentProperty); set => SetValue(PercentProperty, value); }

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        nameof(Accent), typeof(Brush), typeof(TickGauge),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x28, 0x78, 0xFF)), FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>A cor dos traços acesos.</summary>
    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(TickGauge),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x25, 0x30, 0x42)), FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>A cor dos traços apagados.</summary>
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        double cx = w / 2.0, cy = h;                        // centro em baixo, ao meio
        double rOuter = Math.Min(w / 2.0, h) - EdgePad;
        if (rOuter <= TickLength) return;
        double rInner = rOuter - TickLength;
        double frac = Math.Clamp(Percent, 0, 100) / 100.0;

        Color accentColor = (Accent as SolidColorBrush)?.Color ?? Color.FromRgb(0x28, 0x78, 0xFF);
        var trackPen = new Pen(Track, TickWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        trackPen.Freeze();

        for (int i = 0; i < TickCount; i++)
        {
            double t = i / (double)(TickCount - 1);         // 0 (esquerda) → 1 (direita)
            double ang = Math.PI - t * Math.PI;             // 180°..0°, meia-lua de cima
            double dx = Math.Cos(ang), dy = Math.Sin(ang);
            var p1 = new Point(cx + dx * rInner, cy - dy * rInner);
            var p2 = new Point(cx + dx * rOuter, cy - dy * rOuter);

            Pen pen;
            if (t <= frac)
            {
                // os últimos traços acesos (a ponta) ficam mais brilhantes
                double lead = frac - t;
                byte a = (byte)(lead < 0.06 ? 255 : 205);
                var c = Color.FromArgb(a, accentColor.R, accentColor.G, accentColor.B);
                pen = new Pen(new SolidColorBrush(c), TickWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                pen.Freeze();
            }
            else pen = trackPen;

            dc.DrawLine(pen, p1, p2);
        }
    }
}
