using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Imports SVG graphics (from Figma, Illustrator, Inkscape, etc.) into editable LocalCG CgElement shapes and text.
    /// </summary>
    public static class LocalCgSvgImporter
    {
        private sealed class SvgStyle
        {
            public string Fill = "#000000";
            public string Stroke = "";
            public double StrokeWidth = 0;
            public double Opacity = 1.0;
            public string FontFamily = "Segoe UI";
            public double FontSize = 36;
            public bool Bold = false;
            public bool Italic = false;
            public string TextAnchor = "start";

            public SvgStyle Clone() => (SvgStyle)MemberwiseClone();
        }

        private struct SvgMatrix
        {
            public double A, B, C, D, E, F;
            public static SvgMatrix Identity => new() { A = 1, D = 1 };

            public static SvgMatrix Multiply(SvgMatrix m1, SvgMatrix m2) => new()
            {
                A = m1.A * m2.A + m1.C * m2.B,
                B = m1.B * m2.A + m1.D * m2.B,
                C = m1.A * m2.C + m1.C * m2.D,
                D = m1.B * m2.C + m1.D * m2.D,
                E = m1.A * m2.E + m1.C * m2.F + m1.E,
                F = m1.B * m2.E + m1.D * m2.F + m1.F
            };

            public (double X, double Y) Transform(double x, double y) =>
                (A * x + C * y + E, B * x + D * y + F);

            public double ScaleX => Math.Sqrt(A * A + B * B);
            public double ScaleY => Math.Sqrt(C * C + D * D);
        }

        public static List<CgElement> ImportFile(string svgPath)
        {
            var doc = XDocument.Load(svgPath);
            var root = doc.Root;
            if (root == null) return new List<CgElement>();

            // Parse viewBox or width/height
            double vbX = 0, vbY = 0, vbW = 1920, vbH = 1080;
            string? vbAttr = root.Attribute("viewBox")?.Value;
            if (!string.IsNullOrWhiteSpace(vbAttr))
            {
                var nums = ParseNumbers(vbAttr);
                if (nums.Count >= 4 && nums[2] > 0 && nums[3] > 0)
                {
                    vbX = nums[0]; vbY = nums[1]; vbW = nums[2]; vbH = nums[3];
                }
            }
            else
            {
                double w = ParseLength(root.Attribute("width")?.Value, 1920);
                double h = ParseLength(root.Attribute("height")?.Value, 1080);
                if (w > 0 && h > 0) { vbW = w; vbH = h; }
            }

            // Map SVG viewBox to 1920x1080 canvas (exact 1:1 if already 1920x1080, otherwise uniform fit)
            double fitScale = (Math.Abs(vbW - 1920) < 2 && Math.Abs(vbH - 1080) < 2)
                ? 1.0
                : Math.Min(1920.0 / vbW, 1080.0 / vbH);
            double offX = (1920.0 - vbW * fitScale) * 0.5 - vbX * fitScale;
            double offY = (1080.0 - vbH * fitScale) * 0.5 - vbY * fitScale;

            var rootMatrix = new SvgMatrix { A = fitScale, D = fitScale, E = offX, F = offY };

            // Collect linearGradient & radialGradient definitions (including inside <defs> and xlink:href inheritance)
            var rawGradNodes = root.Descendants()
                .Where(e => e.Name.LocalName.Equals("linearGradient", StringComparison.OrdinalIgnoreCase) ||
                            e.Name.LocalName.Equals("radialGradient", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var gradients = new Dictionary<string, (string StartHex, string EndHex)>(StringComparer.OrdinalIgnoreCase);
            var gradHrefs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var gn in rawGradNodes)
            {
                string? id = gn.Attribute("id")?.Value;
                if (string.IsNullOrWhiteSpace(id)) continue;
                var stops = gn.Elements().Where(e => e.Name.LocalName.Equals("stop", StringComparison.OrdinalIgnoreCase)).ToList();
                var colors = new List<string>();
                foreach (var st in stops)
                {
                    string c = GetStyleOrAttr(st, "stop-color");
                    string hex = NormalizeSvgColor(c);
                    if (!string.IsNullOrEmpty(hex)) colors.Add(hex);
                }
                if (colors.Count >= 2)
                    gradients[id] = (colors[0], colors[^1]);
                else if (colors.Count == 1)
                    gradients[id] = (colors[0], "");
                else
                {
                    string? href = gn.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase))?.Value;
                    if (!string.IsNullOrWhiteSpace(href))
                        gradHrefs[id] = href.Trim().TrimStart('#');
                }
            }
            // Resolve chained href / xlink:href gradient stop inheritance
            for (int pass = 0; pass < 4 && gradHrefs.Count > 0; pass++)
            {
                foreach (var kv in gradHrefs.ToList())
                {
                    if (!gradients.ContainsKey(kv.Key) && gradients.TryGetValue(kv.Value, out var inherited))
                    {
                        gradients[kv.Key] = inherited;
                        gradHrefs.Remove(kv.Key);
                    }
                }
            }

            var results = new List<CgElement>();
            string groupId = "svg_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            WalkNode(root, new SvgStyle(), rootMatrix, gradients, results, groupId);
            return results;
        }

        private static void WalkNode(
            XElement node,
            SvgStyle parentStyle,
            SvgMatrix parentMatrix,
            Dictionary<string, (string StartHex, string EndHex)> gradients,
            List<CgElement> output,
            string groupId)
        {
            string tag = node.Name.LocalName.ToLowerInvariant();
            if (tag is "defs" or "style" or "metadata" or "title" or "desc" or "clippath" or "mask" or "filter")
                return;

            var style = ApplyStyle(node, parentStyle);
            var matrix = SvgMatrix.Multiply(parentMatrix, ParseTransform(node.Attribute("transform")?.Value));
            string elName = node.Attribute("id")?.Value ?? tag;

            if (tag is "svg" or "g" or "a" or "symbol")
            {
                foreach (var child in node.Elements())
                    WalkNode(child, style, matrix, gradients, output, groupId);
                return;
            }

            if (style.Opacity <= 0.01) return;

            var (fillHex, gradHex) = ResolveSvgPaint(style.Fill, gradients);
            var (strokeHex, _) = ResolveSvgPaint(style.Stroke, gradients);
            double strokeW = style.StrokeWidth * ((matrix.ScaleX + matrix.ScaleY) * 0.5);

            switch (tag)
            {
                case "rect":
                {
                    double x = ParseLength(node.Attribute("x")?.Value, 0);
                    double y = ParseLength(node.Attribute("y")?.Value, 0);
                    double w = ParseLength(node.Attribute("width")?.Value, 0);
                    double h = ParseLength(node.Attribute("height")?.Value, 0);
                    if (w <= 0.5 || h <= 0.5) break;
                    double rx = ParseLength(node.Attribute("rx")?.Value ?? node.Attribute("ry")?.Value, 0);
                    var (tx, ty) = matrix.Transform(x, y);
                    double tw = Math.Max(4, w * matrix.ScaleX);
                    double th = Math.Max(4, h * matrix.ScaleY);
                    output.Add(new CgElement
                    {
                        Name = elName,
                        Kind = "Rect",
                        GroupId = groupId,
                        X = Math.Round(tx),
                        Y = Math.Round(ty),
                        W = Math.Round(tw),
                        H = Math.Round(th),
                        FillHex = fillHex,
                        GradientHex = gradHex,
                        BorderHex = strokeHex,
                        BorderWidth = string.IsNullOrEmpty(strokeHex) ? 0 : Math.Round(Math.Max(1, strokeW), 1),
                        CornerRadius = Math.Round(rx * matrix.ScaleX, 1),
                        Opacity = Math.Clamp(style.Opacity, 0.05, 1.0)
                    });
                    break;
                }

                case "circle":
                case "ellipse":
                {
                    double cx = ParseLength(node.Attribute("cx")?.Value, 0);
                    double cy = ParseLength(node.Attribute("cy")?.Value, 0);
                    double rx = tag == "circle"
                        ? ParseLength(node.Attribute("r")?.Value, 0)
                        : ParseLength(node.Attribute("rx")?.Value, 0);
                    double ry = tag == "circle"
                        ? rx
                        : ParseLength(node.Attribute("ry")?.Value, rx);
                    if (rx <= 0.5 || ry <= 0.5) break;
                    var (tx, ty) = matrix.Transform(cx - rx, cy - ry);
                    output.Add(new CgElement
                    {
                        Name = elName,
                        Kind = "Ellipse",
                        GroupId = groupId,
                        X = Math.Round(tx),
                        Y = Math.Round(ty),
                        W = Math.Round(Math.Max(4, rx * 2 * matrix.ScaleX)),
                        H = Math.Round(Math.Max(4, ry * 2 * matrix.ScaleY)),
                        FillHex = fillHex,
                        GradientHex = gradHex,
                        BorderHex = strokeHex,
                        BorderWidth = string.IsNullOrEmpty(strokeHex) ? 0 : Math.Round(Math.Max(1, strokeW), 1),
                        Opacity = Math.Clamp(style.Opacity, 0.05, 1.0)
                    });
                    break;
                }

                case "line":
                {
                    double x1 = ParseLength(node.Attribute("x1")?.Value, 0);
                    double y1 = ParseLength(node.Attribute("y1")?.Value, 0);
                    double x2 = ParseLength(node.Attribute("x2")?.Value, 0);
                    double y2 = ParseLength(node.Attribute("y2")?.Value, 0);
                    var (tx1, ty1) = matrix.Transform(x1, y1);
                    var (tx2, ty2) = matrix.Transform(x2, y2);
                    double minX = Math.Min(tx1, tx2);
                    double minY = Math.Min(ty1, ty2);
                    double w = Math.Max(8, Math.Abs(tx2 - tx1));
                    double h = Math.Max(Math.Max(4, strokeW), Math.Abs(ty2 - ty1));
                    output.Add(new CgElement
                    {
                        Name = elName,
                        Kind = "Line",
                        GroupId = groupId,
                        X = Math.Round(minX),
                        Y = Math.Round(minY),
                        W = Math.Round(w),
                        H = Math.Round(h),
                        FillHex = !string.IsNullOrEmpty(strokeHex) ? strokeHex : fillHex,
                        BorderHex = strokeHex,
                        BorderWidth = Math.Round(Math.Max(2, strokeW), 1),
                        Opacity = Math.Clamp(style.Opacity, 0.05, 1.0)
                    });
                    break;
                }

                case "text":
                {
                    string txt = ExtractTextContent(node).Trim();
                    if (string.IsNullOrEmpty(txt)) break;
                    double x = ParseLength(node.Attribute("x")?.Value, 0);
                    double y = ParseLength(node.Attribute("y")?.Value, 0);
                    var (tx, ty) = matrix.Transform(x, y);
                    double fSize = Math.Clamp(style.FontSize * matrix.ScaleY, 10, 240);
                    double estW = Math.Clamp(txt.Length * fSize * 0.65 + 40, 80, 1800);
                    double estH = Math.Clamp(fSize * 1.45, 24, 400);
                    string align = style.TextAnchor switch
                    {
                        "middle" => "Center",
                        "end" => "Right",
                        _ => "Left"
                    };
                    double boxX = align switch
                    {
                        "Center" => tx - estW * 0.5,
                        "Right" => tx - estW,
                        _ => tx
                    };
                    // SVG text y is baseline; shift box upward by ~0.85 * fontSize
                    double boxY = ty - fSize * 0.85;
                    output.Add(new CgElement
                    {
                        Name = elName,
                        Kind = "Text",
                        GroupId = groupId,
                        Text = txt,
                        X = Math.Round(boxX),
                        Y = Math.Round(boxY),
                        W = Math.Round(estW),
                        H = Math.Round(estH),
                        FontFamily = CleanFontFamily(style.FontFamily),
                        FontSize = Math.Round(fSize, 1),
                        Bold = style.Bold,
                        Italic = style.Italic,
                        TextAlign = align,
                        VerticalAlign = "Middle",
                        TextColorHex = string.IsNullOrEmpty(fillHex) ? "#FFFFFF" : fillHex,
                        FillHex = "",
                        OutlineColorHex = strokeHex,
                        OutlineWidth = string.IsNullOrEmpty(strokeHex) ? 0 : Math.Round(Math.Max(0.5, strokeW), 1),
                        DropShadow = false,
                        Opacity = Math.Clamp(style.Opacity, 0.05, 1.0)
                    });
                    break;
                }

                case "polygon":
                case "polyline":
                {
                    var pts = ParseNumbers(node.Attribute("points")?.Value ?? "");
                    if (pts.Count < 4) break;
                    var worldPts = new List<(double X, double Y)>();
                    double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                    for (int i = 0; i + 1 < pts.Count; i += 2)
                    {
                        var (tx, ty) = matrix.Transform(pts[i], pts[i + 1]);
                        worldPts.Add((tx, ty));
                        if (tx < minX) minX = tx;
                        if (ty < minY) minY = ty;
                        if (tx > maxX) maxX = tx;
                        if (ty > maxY) maxY = ty;
                    }
                    double bw = Math.Max(4, maxX - minX);
                    double bh = Math.Max(4, maxY - minY);
                    bool isLine = bh <= Math.Max(8, strokeW * 2) && bw > bh * 4;
                    string normPts = (!isLine && worldPts.Count >= 3)
                        ? EncodeNormalizedPoints(worldPts, minX, minY, bw, bh)
                        : "";
                    output.Add(new CgElement
                    {
                        Name = elName,
                        Kind = isLine ? "Line" : (string.IsNullOrEmpty(normPts) ? "Rect" : "Polygon"),
                        PathPoints = normPts,
                        GroupId = groupId,
                        X = Math.Round(minX),
                        Y = Math.Round(minY),
                        W = Math.Round(bw),
                        H = Math.Round(bh),
                        FillHex = fillHex,
                        GradientHex = gradHex,
                        BorderHex = strokeHex,
                        BorderWidth = string.IsNullOrEmpty(strokeHex) ? 0 : Math.Round(Math.Max(1, strokeW), 1),
                        CornerRadius = 0,
                        Opacity = Math.Clamp(style.Opacity, 0.05, 1.0)
                    });
                    break;
                }

                case "path":
                {
                    string d = node.Attribute("d")?.Value ?? "";
                    if (!TrySamplePath(d, matrix, out var worldPts, out double minX, out double minY, out double maxX, out double maxY))
                        break;
                    double bw = Math.Max(4, maxX - minX);
                    double bh = Math.Max(4, maxY - minY);
                    if (string.IsNullOrEmpty(fillHex) && string.IsNullOrEmpty(strokeHex))
                        break;
                    bool isLine = bh <= Math.Max(8, strokeW * 2) && bw > bh * 4;
                    string normPts = (!isLine && worldPts.Count >= 3)
                        ? EncodeNormalizedPoints(worldPts, minX, minY, bw, bh)
                        : "";
                    output.Add(new CgElement
                    {
                        Name = elName,
                        Kind = isLine ? "Line" : (string.IsNullOrEmpty(normPts) ? "Rect" : "Polygon"),
                        PathPoints = normPts,
                        GroupId = groupId,
                        X = Math.Round(minX),
                        Y = Math.Round(minY),
                        W = Math.Round(bw),
                        H = Math.Round(bh),
                        FillHex = fillHex,
                        GradientHex = gradHex,
                        BorderHex = strokeHex,
                        BorderWidth = string.IsNullOrEmpty(strokeHex) ? 0 : Math.Round(Math.Max(1, strokeW), 1),
                        CornerRadius = 0,
                        Opacity = Math.Clamp(style.Opacity, 0.05, 1.0)
                    });
                    break;
                }
            }
        }

        private static string ExtractTextContent(XElement textNode)
        {
            var tspans = textNode.Elements().Where(e => e.Name.LocalName.Equals("tspan", StringComparison.OrdinalIgnoreCase)).ToList();
            if (tspans.Count == 0) return textNode.Value;
            return string.Join("\n", tspans.Select(t => t.Value.Trim()).Where(s => s.Length > 0));
        }

        private static string CleanFontFamily(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Segoe UI";
            string first = raw.Split(',')[0].Trim().Trim('\'', '"');
            return string.IsNullOrWhiteSpace(first) ? "Segoe UI" : first;
        }

        private static SvgStyle ApplyStyle(XElement node, SvgStyle parent)
        {
            var s = parent.Clone();
            string fill = GetStyleOrAttr(node, "fill");
            if (!string.IsNullOrEmpty(fill)) s.Fill = fill;

            string stroke = GetStyleOrAttr(node, "stroke");
            if (!string.IsNullOrEmpty(stroke)) s.Stroke = stroke;

            string sw = GetStyleOrAttr(node, "stroke-width");
            if (!string.IsNullOrEmpty(sw)) s.StrokeWidth = ParseLength(sw, s.StrokeWidth);

            string op = GetStyleOrAttr(node, "opacity");
            if (!string.IsNullOrEmpty(op) && double.TryParse(op, NumberStyles.Float, CultureInfo.InvariantCulture, out double opVal))
                s.Opacity *= Math.Clamp(opVal, 0, 1);

            string fop = GetStyleOrAttr(node, "fill-opacity");
            if (!string.IsNullOrEmpty(fop) && double.TryParse(fop, NumberStyles.Float, CultureInfo.InvariantCulture, out double fopVal))
                s.Opacity *= Math.Clamp(fopVal, 0, 1);

            string ff = GetStyleOrAttr(node, "font-family");
            if (!string.IsNullOrEmpty(ff)) s.FontFamily = ff;

            string fs = GetStyleOrAttr(node, "font-size");
            if (!string.IsNullOrEmpty(fs)) s.FontSize = ParseLength(fs, s.FontSize);

            string fw = GetStyleOrAttr(node, "font-weight");
            if (!string.IsNullOrEmpty(fw))
                s.Bold = fw.Equals("bold", StringComparison.OrdinalIgnoreCase) || (int.TryParse(fw, out int wNum) && wNum >= 600);

            string fst = GetStyleOrAttr(node, "font-style");
            if (!string.IsNullOrEmpty(fst))
                s.Italic = fst.Equals("italic", StringComparison.OrdinalIgnoreCase) || fst.Equals("oblique", StringComparison.OrdinalIgnoreCase);

            string ta = GetStyleOrAttr(node, "text-anchor");
            if (!string.IsNullOrEmpty(ta)) s.TextAnchor = ta.ToLowerInvariant();

            return s;
        }

        private static string GetStyleOrAttr(XElement node, string propName)
        {
            string? styleAttr = node.Attribute("style")?.Value;
            if (!string.IsNullOrWhiteSpace(styleAttr))
            {
                foreach (var part in styleAttr.Split(';'))
                {
                    int colon = part.IndexOf(':');
                    if (colon <= 0) continue;
                    string k = part.Substring(0, colon).Trim();
                    if (k.Equals(propName, StringComparison.OrdinalIgnoreCase))
                        return part.Substring(colon + 1).Trim();
                }
            }
            return node.Attribute(propName)?.Value?.Trim() ?? "";
        }

        private static (string Primary, string GradientEnd) ResolveSvgPaint(string paint, Dictionary<string, (string StartHex, string EndHex)> gradients)
        {
            if (string.IsNullOrWhiteSpace(paint) || paint.Equals("none", StringComparison.OrdinalIgnoreCase) || paint.Equals("transparent", StringComparison.OrdinalIgnoreCase))
                return ("", "");
            var urlMatch = Regex.Match(paint, @"url\(\s*#([^)]+)\s*\)", RegexOptions.IgnoreCase);
            if (urlMatch.Success && gradients.TryGetValue(urlMatch.Groups[1].Value.Trim(), out var grad))
                return grad;
            return (NormalizeSvgColor(paint), "");
        }

        private static string NormalizeSvgColor(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Equals("none", StringComparison.OrdinalIgnoreCase)) return "";
            string s = raw.Trim();
            if (s.StartsWith("#"))
            {
                if (s.Length == 4) // #RGB -> #RRGGBB
                    return $"#{s[1]}{s[1]}{s[2]}{s[2]}{s[3]}{s[3]}".ToUpperInvariant();
                return s.ToUpperInvariant();
            }
            var rgbMatch = Regex.Match(s, @"rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)", RegexOptions.IgnoreCase);
            if (rgbMatch.Success)
            {
                int r = Math.Clamp(int.Parse(rgbMatch.Groups[1].Value), 0, 255);
                int g = Math.Clamp(int.Parse(rgbMatch.Groups[2].Value), 0, 255);
                int b = Math.Clamp(int.Parse(rgbMatch.Groups[3].Value), 0, 255);
                return $"#{r:X2}{g:X2}{b:X2}";
            }
            try
            {
                var c = System.Drawing.ColorTranslator.FromHtml(s);
                return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }
            catch { return ""; }
        }

        private static SvgMatrix ParseTransform(string? transform)
        {
            var result = SvgMatrix.Identity;
            if (string.IsNullOrWhiteSpace(transform)) return result;

            foreach (Match m in Regex.Matches(transform, @"(translate|scale|matrix)\s*\(([^)]+)\)", RegexOptions.IgnoreCase))
            {
                string fn = m.Groups[1].Value.ToLowerInvariant();
                var nums = ParseNumbers(m.Groups[2].Value);
                SvgMatrix step = SvgMatrix.Identity;
                if (fn == "translate" && nums.Count >= 1)
                {
                    step.E = nums[0];
                    step.F = nums.Count >= 2 ? nums[1] : 0;
                }
                else if (fn == "scale" && nums.Count >= 1)
                {
                    step.A = nums[0];
                    step.D = nums.Count >= 2 ? nums[1] : nums[0];
                }
                else if (fn == "matrix" && nums.Count >= 6)
                {
                    step = new SvgMatrix { A = nums[0], B = nums[1], C = nums[2], D = nums[3], E = nums[4], F = nums[5] };
                }
                result = SvgMatrix.Multiply(result, step);
            }
            return result;
        }

        private static double ParseLength(string? s, double fallback)
        {
            if (string.IsNullOrWhiteSpace(s)) return fallback;
            var m = Regex.Match(s.Trim(), @"[-+]?\d*\.?\d+");
            if (m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                return v;
            return fallback;
        }

        private static List<double> ParseNumbers(string s)
        {
            var list = new List<double>();
            foreach (Match m in Regex.Matches(s ?? "", @"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?"))
            {
                if (double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    list.Add(v);
            }
            return list;
        }

        private static string EncodeNormalizedPoints(List<(double X, double Y)> pts, double minX, double minY, double bw, double bh)
        {
            if (pts.Count < 3 || bw <= 0 || bh <= 0) return "";
            int step = pts.Count > 120 ? (int)Math.Ceiling(pts.Count / 120.0) : 1;
            var sb = new System.Text.StringBuilder(pts.Count * 12);
            for (int i = 0; i < pts.Count; i += step)
            {
                if (sb.Length > 0) sb.Append(';');
                double nx = Math.Clamp((pts[i].X - minX) / bw, 0.0, 1.0);
                double ny = Math.Clamp((pts[i].Y - minY) / bh, 0.0, 1.0);
                sb.Append(nx.ToString("0.###", CultureInfo.InvariantCulture));
                sb.Append(',');
                sb.Append(ny.ToString("0.###", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static bool TrySamplePath(string d, SvgMatrix matrix, out List<(double X, double Y)> worldPts, out double minX, out double minY, out double maxX, out double maxY)
        {
            worldPts = new List<(double X, double Y)>();
            double mnX = double.MaxValue, mnY = double.MaxValue;
            double mxX = double.MinValue, mxY = double.MinValue;
            bool any = false;
            double cx = 0, cy = 0, sx = 0, sy = 0;
            var ptsList = worldPts;

            void AddPt(double px, double py)
            {
                var (tx, ty) = matrix.Transform(px, py);
                if (ptsList.Count == 0 || Math.Abs(ptsList[^1].X - tx) > 0.25 || Math.Abs(ptsList[^1].Y - ty) > 0.25)
                    ptsList.Add((tx, ty));
                if (tx < mnX) mnX = tx;
                if (ty < mnY) mnY = ty;
                if (tx > mxX) mxX = tx;
                if (ty > mxY) mxY = ty;
                any = true;
            }

            void AddCubic(double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3)
            {
                const int steps = 6;
                for (int s = 1; s <= steps; s++)
                {
                    double t = s / (double)steps;
                    double mt = 1.0 - t;
                    double bx = mt * mt * mt * x0 + 3 * mt * mt * t * x1 + 3 * mt * t * t * x2 + t * t * t * x3;
                    double by = mt * mt * mt * y0 + 3 * mt * mt * t * y1 + 3 * mt * t * t * y2 + t * t * t * y3;
                    AddPt(bx, by);
                }
            }

            void AddQuad(double x0, double y0, double x1, double y1, double x2, double y2)
            {
                const int steps = 5;
                for (int s = 1; s <= steps; s++)
                {
                    double t = s / (double)steps;
                    double mt = 1.0 - t;
                    double bx = mt * mt * x0 + 2 * mt * t * x1 + t * t * x2;
                    double by = mt * mt * y0 + 2 * mt * t * y1 + t * t * y2;
                    AddPt(bx, by);
                }
            }

            foreach (Match cmdMatch in Regex.Matches(d ?? "", @"([MmLlHhVvCcSsQqTtAaZz])([^MmLlHhVvCcSsQqTtAaZz]*)"))
            {
                char cmd = cmdMatch.Groups[1].Value[0];
                var nums = ParseNumbers(cmdMatch.Groups[2].Value);
                int i = 0;
                switch (cmd)
                {
                    case 'M':
                    case 'L':
                        while (i + 1 < nums.Count)
                        {
                            cx = nums[i++]; cy = nums[i++];
                            if (cmd == 'M' && i == 2) { sx = cx; sy = cy; }
                            AddPt(cx, cy);
                        }
                        break;
                    case 'm':
                    case 'l':
                        while (i + 1 < nums.Count)
                        {
                            cx += nums[i++]; cy += nums[i++];
                            if (cmd == 'm' && i == 2) { sx = cx; sy = cy; }
                            AddPt(cx, cy);
                        }
                        break;
                    case 'H':
                        while (i < nums.Count) { cx = nums[i++]; AddPt(cx, cy); }
                        break;
                    case 'h':
                        while (i < nums.Count) { cx += nums[i++]; AddPt(cx, cy); }
                        break;
                    case 'V':
                        while (i < nums.Count) { cy = nums[i++]; AddPt(cx, cy); }
                        break;
                    case 'v':
                        while (i < nums.Count) { cy += nums[i++]; AddPt(cx, cy); }
                        break;
                    case 'C':
                        while (i + 5 < nums.Count)
                        {
                            AddCubic(cx, cy, nums[i], nums[i + 1], nums[i + 2], nums[i + 3], nums[i + 4], nums[i + 5]);
                            cx = nums[i + 4]; cy = nums[i + 5];
                            i += 6;
                        }
                        break;
                    case 'c':
                        while (i + 5 < nums.Count)
                        {
                            AddCubic(cx, cy, cx + nums[i], cy + nums[i + 1], cx + nums[i + 2], cy + nums[i + 3], cx + nums[i + 4], cy + nums[i + 5]);
                            cx += nums[i + 4]; cy += nums[i + 5];
                            i += 6;
                        }
                        break;
                    case 'S':
                    case 'Q':
                        while (i + 3 < nums.Count)
                        {
                            AddQuad(cx, cy, nums[i], nums[i + 1], nums[i + 2], nums[i + 3]);
                            cx = nums[i + 2]; cy = nums[i + 3];
                            i += 4;
                        }
                        break;
                    case 's':
                    case 'q':
                        while (i + 3 < nums.Count)
                        {
                            AddQuad(cx, cy, cx + nums[i], cy + nums[i + 1], cx + nums[i + 2], cy + nums[i + 3]);
                            cx += nums[i + 2]; cy += nums[i + 3];
                            i += 4;
                        }
                        break;
                    case 'T':
                        while (i + 1 < nums.Count) { cx = nums[i++]; cy = nums[i++]; AddPt(cx, cy); }
                        break;
                    case 't':
                        while (i + 1 < nums.Count) { cx += nums[i++]; cy += nums[i++]; AddPt(cx, cy); }
                        break;
                    case 'A':
                        while (i + 6 < nums.Count) { cx = nums[i + 5]; cy = nums[i + 6]; AddPt(cx, cy); i += 7; }
                        break;
                    case 'a':
                        while (i + 6 < nums.Count) { cx += nums[i + 5]; cy += nums[i + 6]; AddPt(cx, cy); i += 7; }
                        break;
                    case 'Z':
                    case 'z':
                        cx = sx; cy = sy;
                        break;
                }
            }
            minX = mnX; minY = mnY; maxX = mxX; maxY = mxY;
            return any;
        }
    }
}

