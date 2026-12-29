using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace BullDeck;

/// <summary>
/// Android-Vektorgrafik (VectorDrawable, .xml mit &lt;vector&gt;) in SVG umwandeln, damit sie als Tasten-Icon
/// wie jede SVG-Datei gezeichnet werden kann. Unterstützt: vector (Größe, viewport, tint, alpha), group
/// (Verschieben, Drehen, Skalieren), path (pathData, Füllung, Linie, Transparenz, fillType, Linienenden),
/// clip-path. Farbverweise (@color/…, ?attr/…) und Verläufe werden durch Weiß ersetzt.
/// Keine externen Verweise, keine DTD – die Datei wird nur gelesen.
/// </summary>
public static class VectorDrawable
{
    const string Android = "http://schemas.android.com/apk/res/android";
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Ist das eine Android-Vektorgrafik? (schneller Blick auf den Anfang der Datei)</summary>
    public static bool Looks(string xml) => xml.Contains("<vector", StringComparison.Ordinal);

    /// <summary>SVG-Text oder null, wenn die Datei keine gültige Android-Vektorgrafik ist.</summary>
    public static string? ToSvg(string xml)
    {
        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4_000_000 };
            using var r = XmlReader.Create(new StringReader(xml), settings);
            doc = XDocument.Load(r);
        }
        catch (Exception e) when (e is XmlException or InvalidOperationException) { return null; }
        var v = doc.Root;
        if (v == null || v.Name.LocalName != "vector") return null;

        double vw = Num(v, "viewportWidth", 0), vh = Num(v, "viewportHeight", 0);
        if (vw <= 0 || vh <= 0) return null;
        var sb = new StringBuilder();
        sb.Append("<svg xmlns='http://www.w3.org/2000/svg' width='").Append(F(Dim(v, "width", vw)))
          .Append("' height='").Append(F(Dim(v, "height", vh)))
          .Append("' viewBox='0 0 ").Append(F(vw)).Append(' ').Append(F(vh)).Append('\'');
        var alpha = Num(v, "alpha", 1);
        if (alpha < 1) sb.Append(" opacity='").Append(F(alpha)).Append('\'');
        sb.Append('>');
        // tint: alle Formen in dieser Farbe (wie Android mit tintMode src_in)
        var tint = Color(A(v, "tint"));
        int clipId = 0;
        if (tint != null) sb.Append("<g fill='").Append(tint.Value.rgb).Append("' stroke='").Append(tint.Value.rgb).Append("'>");
        Children(v, sb, tint != null, ref clipId);
        if (tint != null) sb.Append("</g>");
        sb.Append("</svg>");
        return sb.ToString();
    }

    static void Children(XElement parent, StringBuilder sb, bool tinted, ref int clipId)
    {
        // clip-path gilt für die folgenden Geschwister in derselben Gruppe
        int open = 0;
        foreach (var e in parent.Elements())
        {
            switch (e.Name.LocalName)
            {
                case "clip-path":
                    if (A(e, "pathData") is { Length: > 0 } cd)
                    {
                        var id = "c" + clipId++;
                        sb.Append("<clipPath id='").Append(id).Append("'><path d='").Append(Esc(cd)).Append("'/></clipPath><g clip-path='url(#").Append(id).Append(")'>");
                        open++;
                    }
                    break;
                case "group":
                    sb.Append("<g");
                    var t = Transform(e);
                    if (t.Length > 0) sb.Append(" transform='").Append(t).Append('\'');
                    sb.Append('>');
                    Children(e, sb, tinted, ref clipId);
                    sb.Append("</g>");
                    break;
                case "path":
                    Path(e, sb, tinted);
                    break;
            }
        }
        for (; open > 0; open--) sb.Append("</g>");
    }

    static void Path(XElement p, StringBuilder sb, bool tinted)
    {
        if (A(p, "pathData") is not { Length: > 0 } d) return;
        sb.Append("<path d='").Append(Esc(d)).Append('\'');
        var fill = ColorOrRef(p, "fillColor");
        var stroke = ColorOrRef(p, "strokeColor");
        double fa = Num(p, "fillAlpha", 1), sa = Num(p, "strokeAlpha", 1);
        if (fill == null) sb.Append(" fill='none'");
        else
        {
            if (!tinted) sb.Append(" fill='").Append(fill.Value.rgb).Append('\'');
            if (fill.Value.a * fa < 1) sb.Append(" fill-opacity='").Append(F(fill.Value.a * fa)).Append('\'');
        }
        if (A(p, "fillType") == "evenOdd") sb.Append(" fill-rule='evenodd'");
        var sw = Num(p, "strokeWidth", 0);
        if (stroke != null && sw > 0)
        {
            if (!tinted) sb.Append(" stroke='").Append(stroke.Value.rgb).Append('\'');
            sb.Append(" stroke-width='").Append(F(sw)).Append('\'');
            if (stroke.Value.a * sa < 1) sb.Append(" stroke-opacity='").Append(F(stroke.Value.a * sa)).Append('\'');
            var cap = A(p, "strokeLineCap");
            if (cap is "round" or "square") sb.Append(" stroke-linecap='").Append(cap).Append('\'');
            var join = A(p, "strokeLineJoin");
            if (join is "round" or "bevel") sb.Append(" stroke-linejoin='").Append(join).Append('\'');
            var ml = Num(p, "strokeMiterLimit", 4);
            if (ml != 4) sb.Append(" stroke-miterlimit='").Append(F(ml)).Append('\'');
        }
        else if (tinted) sb.Append(" stroke='none'");
        sb.Append("/>");
    }

    /// <summary>Gruppe: Android wendet Skalieren und Drehen um den Drehpunkt an, dann Verschieben.</summary>
    static string Transform(XElement g)
    {
        double tx = Num(g, "translateX", 0), ty = Num(g, "translateY", 0), rot = Num(g, "rotation", 0);
        double px = Num(g, "pivotX", 0), py = Num(g, "pivotY", 0), sx = Num(g, "scaleX", 1), sy = Num(g, "scaleY", 1);
        var t = new StringBuilder();
        if (tx != 0 || ty != 0) t.Append("translate(").Append(F(tx)).Append(' ').Append(F(ty)).Append(") ");
        if (rot != 0 || sx != 1 || sy != 1)
        {
            t.Append("translate(").Append(F(px)).Append(' ').Append(F(py)).Append(") ");
            if (rot != 0) t.Append("rotate(").Append(F(rot)).Append(") ");
            if (sx != 1 || sy != 1) t.Append("scale(").Append(F(sx)).Append(' ').Append(F(sy)).Append(") ");
            t.Append("translate(").Append(F(-px)).Append(' ').Append(F(-py)).Append(')');
        }
        return t.ToString().Trim();
    }

    static string? A(XElement e, string name) => (string?)e.Attribute(XName.Get(name, Android))?.Value.Trim();

    static double Num(XElement e, string name, double def) =>
        A(e, name) is { } s && double.TryParse(s, NumberStyles.Float, Inv, out var d) && double.IsFinite(d) ? d : def;

    /// <summary>Größe wie „24dp“, „48px“ – nur die Zahl; ungültig = Viewport.</summary>
    static double Dim(XElement e, string name, double def)
    {
        if (A(e, name) is not { } s) return def;
        var n = new string(s.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
        return double.TryParse(n, NumberStyles.Float, Inv, out var d) && d > 0 && d < 10000 ? d : def;
    }

    /// <summary>Farbe; Verweis (@color/…, ?attr/…) oder Verlauf → Weiß, fehlend → null.</summary>
    static (string rgb, double a)? ColorOrRef(XElement e, string name)
    {
        var s = A(e, name);
        if (s == null)
            // Verlauf als <aapt:attr name="android:fillColor"><gradient …/></aapt:attr>
            return e.Elements().Any(x => x.Name.LocalName == "attr" && ((string?)x.Attribute("name"))?.EndsWith(name) == true) ? ("#FFFFFF", 1) : null;
        if (s.StartsWith('@') || s.StartsWith('?')) return ("#FFFFFF", 1);
        return Color(s);
    }

    /// <summary>#RGB, #ARGB, #RRGGBB, #AARRGGBB → (#RRGGBB, Deckkraft 0…1).</summary>
    static (string rgb, double a)? Color(string? s)
    {
        if (s is not { Length: > 1 } || s[0] != '#' || !s.Skip(1).All(Uri.IsHexDigit)) return null;
        var h = s[1..];
        string a = "FF", rgb;
        switch (h.Length)
        {
            case 3: rgb = $"{h[0]}{h[0]}{h[1]}{h[1]}{h[2]}{h[2]}"; break;
            case 4: a = $"{h[0]}{h[0]}"; rgb = $"{h[1]}{h[1]}{h[2]}{h[2]}{h[3]}{h[3]}"; break;
            case 6: rgb = h; break;
            case 8: a = h[..2]; rgb = h[2..]; break;
            default: return null;
        }
        if (a == "00") return null;   // ganz durchsichtig = nichts zeichnen
        return ("#" + rgb.ToUpperInvariant(), int.Parse(a, NumberStyles.HexNumber) / 255.0);
    }

    static string F(double d) => Math.Round(d, 4).ToString(Inv);

    /// <summary>pathData kommt in ein Attribut mit einfachen Anführungszeichen.</summary>
    static string Esc(string s) => s.Replace("&", "&amp;").Replace("'", "&apos;").Replace("<", "&lt;");
}
