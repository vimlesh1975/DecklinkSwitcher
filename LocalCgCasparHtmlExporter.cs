using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Exports a Local CG CgPage as a single self-contained, CasparCG-compatible HTML5 template.
    /// Implements standard CasparCG JS hooks: play(), stop(), next(), update(data) (XML &amp; JSON).
    /// </summary>
    public static class LocalCgCasparHtmlExporter
    {
        private static readonly Regex PlaceholderRx = new(@"\{\{([^{}|]+?)(?:\|([^{}]*))?\}\}", RegexOptions.Compiled);

        public static string GenerateHtml(CgPage page)
        {
            var elementsDto = new List<object>();
            var fieldDocLines = new List<string>();
            int fieldIndex = 0;

            foreach (var el in page.Elements)
            {
                if (!el.Visible) continue;

                string fillHex = LocalCgBrandKitStore.ResolveColor(el.FillHex ?? "");
                string gradHex = LocalCgBrandKitStore.ResolveColor(el.GradientHex ?? "");
                string borderHex = LocalCgBrandKitStore.ResolveColor(el.BorderHex ?? "");
                string textHex = LocalCgBrandKitStore.ResolveColor(el.TextColorHex ?? "#FFFFFF");
                string outlineHex = LocalCgBrandKitStore.ResolveColor(el.OutlineColorHex ?? "#000000");
                string fontFamily = LocalCgBrandKitStore.ResolveFont(el.FontFamily ?? "Segoe UI");
                string rawText = el.Text ?? "";
                string resolvedText = LocalCgDataBinder.ResolveText(page, rawText);

                Dictionary<string, string>? placeholderDefaults = null;
                var placeholderMatches = PlaceholderRx.Matches(rawText);
                if (placeholderMatches.Count > 0)
                {
                    placeholderDefaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (Match m in placeholderMatches)
                    {
                        string key = m.Groups[1].Value.Trim().ToLowerInvariant();
                        if (!string.IsNullOrEmpty(key) && !placeholderDefaults.ContainsKey(key))
                        {
                            placeholderDefaults[key] = LocalCgDataBinder.ResolveText(page, m.Value);
                        }
                    }
                }

                string? imageDataUri = null;
                if (string.Equals(el.Kind, "Image", StringComparison.OrdinalIgnoreCase))
                {
                    string imgPath = LocalCgBrandKitStore.ResolveImage(LocalCgDataBinder.ResolveText(page, el.ImagePath ?? ""));
                    imageDataUri = ResolveImageForHtml(imgPath);
                }

                string? fieldKey = null;
                if (string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(el.Kind, "Image", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(el.Kind, "Badge", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(el.Kind, "ProgressBar", StringComparison.OrdinalIgnoreCase))
                {
                    fieldKey = $"f{fieldIndex++}";
                    var placeholders = placeholderMatches
                        .Select(m => m.Groups[1].Value.Trim())
                        .Where(k => !string.IsNullOrEmpty(k))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    string phHint = placeholders.Count > 0 ? $" | placeholders: {string.Join(", ", placeholders)}" : "";
                    string safeName = (el.Name ?? "").Replace("--", "—", StringComparison.Ordinal);
                    fieldDocLines.Add($"  {fieldKey} -> \"{safeName}\" ({el.Kind}){phHint}");
                }

                double progressPct = Math.Clamp(el.ProgressPercent, 0.0, 100.0);
                if (string.Equals(el.Kind, "ProgressBar", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(resolvedText))
                {
                    string cleanedPct = resolvedText.Replace("%", "").Trim();
                    if (double.TryParse(cleanedPct, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double parsedPct))
                        progressPct = Math.Clamp(parsedPct, 0.0, 100.0);
                }

                var kfs = el.HasKeyframes
                    ? el.Keyframes
                        .OrderBy(k => k.TimeMs)
                        .Select(k => new
                        {
                            t = k.TimeMs,
                            x = Math.Round(k.X, 2),
                            y = Math.Round(k.Y, 2),
                            w = Math.Round(k.W, 2),
                            h = Math.Round(k.H, 2),
                            rot = Math.Round(k.RotationDeg, 2),
                            op = Math.Round(k.Opacity, 4),
                            ease = k.Easing ?? "EaseInOutCubic",
                            props = string.IsNullOrWhiteSpace(k.Props) ? null : k.Props
                        }).ToList()
                    : null;

                var polyPts = ParsePathPoints(el.PathPoints);

                string resolvedAnimIn = string.IsNullOrWhiteSpace(el.AnimationType) ||
                                        string.Equals(el.AnimationType, "Page", StringComparison.OrdinalIgnoreCase)
                    ? (page.AnimationType ?? "SlideLeft")
                    : el.AnimationType;
                string resolvedPageOut = string.IsNullOrWhiteSpace(page.AnimationOutType) ||
                                         string.Equals(page.AnimationOutType, "Same", StringComparison.OrdinalIgnoreCase)
                    ? "Same"
                    : page.AnimationOutType;
                string resolvedAnimOut = string.IsNullOrWhiteSpace(el.AnimationOutType) ||
                                         string.Equals(el.AnimationOutType, "Same", StringComparison.OrdinalIgnoreCase)
                    ? (resolvedPageOut == "Same" ? resolvedAnimIn : resolvedPageOut)
                    : el.AnimationOutType;

                elementsDto.Add(new
                {
                    id = el.Id,
                    name = el.Name,
                    fieldKey,
                    kind = el.Kind,
                    x = Math.Round(el.X, 2),
                    y = Math.Round(el.Y, 2),
                    w = Math.Round(el.W, 2),
                    h = Math.Round(el.H, 2),
                    rot = Math.Round(el.RotationDeg, 2),
                    op = Math.Round(el.Opacity, 4),
                    rawText,
                    text = resolvedText,
                    placeholderDefaults,
                    clockFormat = el.ClockFormat ?? "HH:mm:ss",
                    fontFamily,
                    fontSize = Math.Round(el.FontSize, 2),
                    bold = el.Bold,
                    italic = el.Italic,
                    upperCase = el.UpperCase,
                    textAlign = el.TextAlign ?? "Left",
                    verticalAlign = el.VerticalAlign ?? "Middle",
                    textColor = textHex,
                    outlineColor = outlineHex,
                    outlineWidth = Math.Round(el.OutlineWidth, 2),
                    dropShadow = el.DropShadow,
                    shadowOffsetX = Math.Round(el.ShadowOffsetX, 2),
                    shadowOffsetY = Math.Round(el.ShadowOffsetY, 2),
                    shadowBlur = Math.Round(el.ShadowBlur, 2),
                    letterSpacing = Math.Round(el.LetterSpacing, 2),
                    autoSizeBg = el.AutoSizeBackground,
                    bgPadX = Math.Round(el.BgPadX, 2),
                    bgPadY = Math.Round(el.BgPadY, 2),
                    fillHex,
                    gradHex,
                    borderHex,
                    borderWidth = Math.Round(el.BorderWidth, 2),
                    cornerRadius = Math.Round(el.CornerRadius, 2),
                    imageSrc = imageDataUri ?? "",
                    imageFit = "Stretch",
                    progressValue = Math.Round(progressPct, 2),
                    progressShowPercent = el.ProgressShowPercent,
                    timerStartSec = el.TimerDurationSec,
                    timerCountDown = !el.TimerCountUp,
                    starPoints = 5,
                    starInnerRatio = 0.40,
                    pathPoints = polyPts,
                    maskShape = el.MaskShape ?? "None",
                    maskCornerRadius = Math.Round(el.CornerRadius > 0 ? el.CornerRadius : 24.0, 2),
                    animIn = resolvedAnimIn,
                    animOut = resolvedAnimOut,
                    easing = string.IsNullOrWhiteSpace(el.EasingType) || string.Equals(el.EasingType, "Page", StringComparison.OrdinalIgnoreCase) ? (page.EasingType ?? "EaseOutCubic") : el.EasingType,
                    animDurMs = el.AnimationDurationMs > 0 ? el.AnimationDurationMs : Math.Max(150, page.AnimationDurationMs),
                    animDelayMs = Math.Max(0, el.AnimationDelayMs),
                    loopSec = Math.Max(0, el.LoopIntervalSec),
                    rollerStatic = el.StayStaticOnRoller,
                    stepIndex = page.IsMultiPage ? el.StepIndex : -1,
                    keyframes = kfs
                });
            }

            var templateConfig = new
            {
                name = page.Name,
                pageType = page.PageType ?? "Standard",
                isMultiPage = page.IsMultiPage,
                multiPageStepCount = page.IsMultiPage ? Math.Clamp(page.MultiPageStepCount, 2, 10) : 1,
                hasTimeline = page.HasTimeline,
                timelineDurationMs = Math.Max(250, page.TimelineDurationMs),
                timelineHoldMs = Math.Max(0, page.TimelineHoldMs),
                timelineLoopStartMs = Math.Max(0, page.TimelineLoopStartMs),
                timelineLoop = page.TimelineLoop,
                animIn = page.AnimationType ?? "SlideLeft",
                animOut = string.IsNullOrWhiteSpace(page.AnimationOutType) || string.Equals(page.AnimationOutType, "Same", StringComparison.OrdinalIgnoreCase) ? (page.AnimationType ?? "SlideLeft") : page.AnimationOutType,
                easing = page.EasingType ?? "EaseOutCubic",
                animDurMs = Math.Max(150, page.AnimationDurationMs),
                rollerSpeedPxPerSec = Math.Clamp(page.RollerSpeedPxPerSec > 0 ? page.RollerSpeedPxPerSec : 90.0, 20.0, 400.0),
                rollerHeightPx = Math.Max(1080, page.RollerHeightPx),
                crawlWidthPx = Math.Max(1920, page.CrawlWidthPx),
                rollerLoop = page.RollerLoop,
                elements = elementsDto
            };

            string jsonPayload = JsonSerializer.Serialize(templateConfig)
                .Replace("</", "<\\/", StringComparison.Ordinal);

            string safeTitle = WebUtility.HtmlEncode(page.Name ?? "DecklinkSwitcher CG");
            string fieldsComment = fieldDocLines.Count > 0
                ? string.Join("\n", fieldDocLines).Replace("--", "—", StringComparison.Ordinal)
                : "  (No dynamic text/image fields)";

            return $$$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=1920, height=1080, initial-scale=1.0" />
<title>{{{safeTitle}}} — CasparCG HTML5 Template</title>
<!--
  Exported from DecklinkSwitcher Local CG Designer
  CasparCG HTML5 Producer compatible: play(), stop(), next(), update(data)

  Dynamic fields for CasparCG CG UPDATE (XML <componentData id="..."> or JSON):
{{{fieldsComment}}}

  Tip for browser preview outside CasparCG:
    Open with ?preview=1  OR  press [Space] to toggle Play/Stop, [N] for Next.
-->
<style>
  html, body {
    margin: 0;
    padding: 0;
    width: 100%;
    height: 100%;
    overflow: hidden;
    background: transparent;
    -webkit-font-smoothing: antialiased;
  }
  #stage {
    position: absolute;
    left: 0;
    top: 0;
    width: 1920px;
    height: 1080px;
    overflow: hidden;
    transform-origin: 0 0;
    opacity: 0;
  }
  .cg-el {
    position: absolute;
    box-sizing: border-box;
    transform-origin: center center;
    will-change: transform, opacity, clip-path;
  }
  .cg-text {
    display: flex;
    white-space: pre-wrap;
    word-break: break-word;
    line-height: 1.15;
    overflow: visible;
  }
  .cg-img {
    width: 100%;
    height: 100%;
    display: block;
    user-select: none;
    pointer-events: none;
  }
  .cg-svg {
    width: 100%;
    height: 100%;
    display: block;
    overflow: visible;
  }
</style>
</head>
<body>
<div id="stage"></div>
<script>
(function () {
  "use strict";

  const CFG = {{{jsonPayload}}};
  const stage = document.getElementById("stage");
  const nodes = [];
  const fieldValues = Object.create(null);
  let state = "idle"; // idle | in | out
  let startTimeMs = 0;
  let lastInTimeMs = 0;
  let lastRollerDistPx = 0;
  let rollerStopBaseDistPx = 0;
  let slideStep = 0;
  let activeMultiStep = 0;
  let prevMultiStep = -1;
  let stepChangeMs = 0;
  let rafId = 0;
  let timerStartEpochMs = performance.now();

  function fitStage() {
    const sx = window.innerWidth / 1920;
    const sy = window.innerHeight / 1080;
    const s = Math.min(sx, sy);
    stage.style.transform = "scale(" + s + ")";
  }
  window.addEventListener("resize", fitStage);
  fitStage();

  function ease(t, name) {
    t = Math.max(0, Math.min(1, t));
    switch (name || "EaseInOutCubic") {
      case "Linear": return t;
      case "EaseInCubic": return t * t * t;
      case "EaseOutCubic": return 1 - Math.pow(1 - t, 3);
      case "EaseOutBack": return 1 + 2.70158 * Math.pow(t - 1, 3) + 1.70158 * Math.pow(t - 1, 2);
      case "EaseOutBounce": {
        const n1 = 7.5625, d1 = 2.75;
        if (t < 1 / d1) return n1 * t * t;
        if (t < 2 / d1) { t -= 1.5 / d1; return n1 * t * t + 0.75; }
        if (t < 2.5 / d1) { t -= 2.25 / d1; return n1 * t * t + 0.9375; }
        t -= 2.625 / d1; return n1 * t * t + 0.984375;
      }
      default: return t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2;
    }
  }

  function affectsProp(kf, prop) {
    if (!kf.props) return true;
    const parts = kf.props.split(",");
    for (let i = 0; i < parts.length; i++) {
      if (parts[i].trim().toLowerCase() === prop.toLowerCase()) return true;
    }
    return false;
  }

  function evalPair(kfs, prop, tMs, defA, defB, pick) {
    let first = null, last = null, prev = null, next = null;
    for (let i = 0; i < kfs.length; i++) {
      const k = kfs[i];
      if (!affectsProp(k, prop)) continue;
      if (!first) first = k;
      last = k;
      if (k.t <= tMs) prev = k;
      if (!next && k.t >= tMs) next = k;
    }
    if (!first) return [defA, defB];
    if (!prev || tMs <= first.t) return pick(first);
    if (!next || tMs >= last.t) return pick(last);
    if (prev === next) return pick(prev);
    const u = Math.max(0, Math.min(1, (tMs - prev.t) / Math.max(1, next.t - prev.t)));
    const e = ease(u, next.ease);
    const p0 = pick(prev), p1 = pick(next);
    return [p0[0] + (p1[0] - p0[0]) * e, p0[1] + (p1[1] - p0[1]) * e];
  }

  function evalScalar(kfs, prop, tMs, defV, pick) {
    let first = null, last = null, prev = null, next = null;
    for (let i = 0; i < kfs.length; i++) {
      const k = kfs[i];
      if (!affectsProp(k, prop)) continue;
      if (!first) first = k;
      last = k;
      if (k.t <= tMs) prev = k;
      if (!next && k.t >= tMs) next = k;
    }
    if (!first) return defV;
    if (!prev || tMs <= first.t) return pick(first);
    if (!next || tMs >= last.t) return pick(last);
    if (prev === next) return pick(prev);
    const u = Math.max(0, Math.min(1, (tMs - prev.t) / Math.max(1, next.t - prev.t)));
    const e = ease(u, next.ease);
    const v0 = pick(prev), v1 = pick(next);
    return v0 + (v1 - v0) * e;
  }

  function evalPose(el, tMs) {
    const kfs = el.keyframes;
    if (!kfs || kfs.length === 0) {
      return { x: el.x, y: el.y, w: el.w, h: el.h, rot: el.rot, op: el.op };
    }
    const pos = evalPair(kfs, "Pos", tMs, el.x, el.y, k => [k.x, k.y]);
    const sz = evalPair(kfs, "Size", tMs, el.w, el.h, k => [k.w, k.h]);
    const rot = evalScalar(kfs, "Rot", tMs, el.rot, k => k.rot);
    const op = evalScalar(kfs, "Op", tMs, el.op, k => k.op);
    return { x: pos[0], y: pos[1], w: Math.max(8, sz[0]), h: Math.max(8, sz[1]), rot: rot, op: Math.max(0, Math.min(1, op)) };
  }

  function buildMaskClipPath(el) {
    switch ((el.maskShape || "None").toLowerCase()) {
      case "circle": return "circle(50% at 50% 50%)";
      case "ellipse": return "ellipse(50% 50% at 50% 50%)";
      case "roundedrect": return "inset(0 round " + (el.maskCornerRadius || 24) + "px)";
      case "diamond": return "polygon(50% 0%, 100% 50%, 50% 100%, 0% 50%)";
      case "triangle": return "polygon(50% 0%, 100% 100%, 0% 100%)";
      case "slanted": return "polygon(12% 0%, 100% 0%, 88% 100%, 0% 100%)";
      case "star": return "polygon(50% 0%, 61% 35%, 98% 35%, 68% 57%, 79% 91%, 50% 70%, 21% 91%, 32% 57%, 2% 35%, 39% 35%)";
      default: return "";
    }
  }

  function buildBgCss(fill, grad) {
    if (!fill) return "transparent";
    if (grad) return "linear-gradient(90deg, " + fill + ", " + grad + ")";
    return fill;
  }

  function buildFontStack(fam) {
    const safe = String(fam || "Segoe UI").replace(/['"\\]/g, "");
    return "'" + safe + "', 'Segoe UI', Arial, sans-serif";
  }

  function formatClock(fmt) {
    const d = new Date();
    const pad = n => String(n).padStart(2, "0");
    const h24 = d.getHours();
    const h12 = h24 % 12 || 12;
    const months = ["Jan","Feb","Mar","Apr","May","Jun","Jul","Aug","Sep","Oct","Nov","Dec"];
    return (fmt || "HH:mm:ss")
      .replace(/yyyy/g, d.getFullYear())
      .replace(/MMM/g, months[d.getMonth()])
      .replace(/MM/g, pad(d.getMonth() + 1))
      .replace(/dd/g, pad(d.getDate()))
      .replace(/HH/g, pad(h24))
      .replace(/hh/g, pad(h12))
      .replace(/mm/g, pad(d.getMinutes()))
      .replace(/ss/g, pad(d.getSeconds()))
      .replace(/tt/g, h24 >= 12 ? "PM" : "AM");
  }

  function formatTimer(el) {
    const elapsedSec = Math.floor((performance.now() - timerStartEpochMs) / 1000);
    const startSec = (typeof el.timerStartSec === "number" && isFinite(el.timerStartSec)) ? Math.max(0, Math.floor(el.timerStartSec)) : 0;
    const val = el.timerCountDown ? Math.max(0, startSec - elapsedSec) : Math.max(0, elapsedSec);
    const h = Math.floor(val / 3600);
    const m = Math.floor((val % 3600) / 60);
    const s = val % 60;
    if (h > 0) {
      return String(h).padStart(2, "0") + ":" + String(m).padStart(2, "0") + ":" + String(s).padStart(2, "0");
    }
    return String(m).padStart(2, "0") + ":" + String(s).padStart(2, "0");
  }

  function splitTextSlides(txt) {
    if (!txt) return [""];
    const parts = txt.split(/\r?\n---\r?\n|\r?\n---|---\r?\n/);
    if (parts.length <= 1) return [txt];
    const cleaned = parts.map(s => s.trim()).filter(Boolean);
    return cleaned.length > 0 ? cleaned : [txt];
  }

  function resolveRawTemplateText(el) {
    const directKey = el.fieldKey ? fieldValues[el.fieldKey.toLowerCase()] : undefined;
    const nameKey = el.name ? fieldValues[el.name.toLowerCase()] : undefined;
    if (directKey !== undefined) return directKey;
    if (nameKey !== undefined) return nameKey;

    let txt = (el.rawText !== undefined && el.rawText !== null && el.rawText !== "") ? el.rawText : (el.text || "");
    if (txt.indexOf("{{") >= 0) {
      const defs = el.placeholderDefaults || null;
      txt = txt.replace(/\{\{([^{}|]+?)(?:\|([^{}]*))?\}\}/g, function (_, key, inlineDef) {
        const lk = key.trim().toLowerCase();
        if (fieldValues[lk] !== undefined) return fieldValues[lk];
        if (defs && defs[lk] !== undefined) return defs[lk];
        return inlineDef !== undefined ? inlineDef : "";
      });
    }
    return txt;
  }

  function resolveTextValue(el, slideOverride) {
    if (el.kind === "Clock") return formatClock(el.clockFormat);
    if (el.kind === "Timer") return formatTimer(el);

    const txt = resolveRawTemplateText(el);
    const slides = splitTextSlides(txt);
    const idx = (typeof slideOverride === "number" && slideOverride >= 0) ? slideOverride : slideStep;
    return slides[idx % slides.length];
  }

  function resolveProgressValue(el) {
    const directKey = el.fieldKey ? fieldValues[el.fieldKey.toLowerCase()] : undefined;
    const nameKey = el.name ? fieldValues[el.name.toLowerCase()] : undefined;
    let raw = directKey !== undefined ? directKey : (nameKey !== undefined ? nameKey : null);
    if (raw === null && el.rawText && el.rawText.indexOf("{{") >= 0) {
      raw = resolveRawTemplateText(el);
    }
    if (raw !== null && raw !== undefined) {
      const parsed = parseFloat(String(raw).replace(/%/g, "").trim());
      if (isFinite(parsed)) return Math.max(0, Math.min(100, parsed));
    }
    const base = (typeof el.progressValue === "number" && isFinite(el.progressValue)) ? el.progressValue : 50;
    return Math.max(0, Math.min(100, base));
  }

  function buildPolygonPoints(el) {
    const w = el.w, h = el.h;
    if (el.kind === "Triangle") {
      return (w / 2) + ",0 " + w + "," + h + " 0," + h;
    }
    if (el.kind === "Star") {
      const pts = [];
      const n = el.starPoints || 5;
      const cx = w / 2, cy = h / 2, rx = w / 2, ry = h / 2;
      const inner = el.starInnerRatio || 0.40;
      for (let i = 0; i < n * 2; i++) {
        const r = i % 2 === 0 ? 1 : inner;
        const ang = (Math.PI * i) / n - Math.PI / 2;
        pts.push((cx + Math.cos(ang) * rx * r).toFixed(1) + "," + (cy + Math.sin(ang) * ry * r).toFixed(1));
      }
      return pts.join(" ");
    }
    if (el.pathPoints && el.pathPoints.length >= 6) {
      const pts = [];
      for (let i = 0; i + 1 < el.pathPoints.length; i += 2) {
        pts.push((el.pathPoints[i] * w).toFixed(1) + "," + (el.pathPoints[i + 1] * h).toFixed(1));
      }
      return pts.join(" ");
    }
    return "0,0 " + w + ",0 " + w + "," + h + " 0," + h;
  }

  function buildDom() {
    stage.innerHTML = "";
    nodes.length = 0;
    for (let i = 0; i < CFG.elements.length; i++) {
      const el = CFG.elements[i];
      const div = document.createElement("div");
      div.className = "cg-el";
      div.style.left = el.x + "px";
      div.style.top = el.y + "px";
      div.style.width = el.w + "px";
      div.style.height = el.h + "px";
      div.style.opacity = el.op;
      if (el.rot) div.style.transform = "rotate(" + el.rot + "deg)";
      const maskClip = buildMaskClipPath(el);
      if (maskClip) div.style.clipPath = maskClip;

      let textSpan = null;
      let imgEl = null;
      let progressFill = null;
      let progressLabel = null;

      if (el.kind === "Text" || el.kind === "Clock" || el.kind === "Timer") {
        div.classList.add("cg-text");
        div.style.fontFamily = buildFontStack(el.fontFamily);
        div.style.fontSize = el.fontSize + "px";
        div.style.fontWeight = el.bold ? "700" : "400";
        div.style.fontStyle = el.italic ? "italic" : "normal";
        if (el.upperCase) div.style.textTransform = "uppercase";
        div.style.color = el.textColor || "#FFFFFF";
        if (el.letterSpacing) div.style.letterSpacing = el.letterSpacing + "px";
        div.style.justifyContent = el.textAlign === "Center" ? "center" : (el.textAlign === "Right" ? "flex-end" : "flex-start");
        div.style.alignItems = el.verticalAlign === "Top" ? "flex-start" : (el.verticalAlign === "Bottom" ? "flex-end" : "center");
        div.style.textAlign = (el.textAlign || "Left").toLowerCase();
        if (el.outlineWidth > 0) div.style.webkitTextStroke = el.outlineWidth + "px " + (el.outlineColor || "#000");
        if (el.dropShadow) div.style.textShadow = (el.shadowOffsetX || 3) + "px " + (el.shadowOffsetY || 3) + "px " + (el.shadowBlur || 2) + "px rgba(0,0,0,0.75)";

        textSpan = document.createElement("span");
        textSpan.textContent = resolveTextValue(el);

        if (el.autoSizeBg && (el.fillHex || (el.borderWidth > 0 && el.borderHex))) {
          const pill = document.createElement("span");
          pill.style.display = "inline-block";
          pill.style.boxSizing = "border-box";
          pill.style.maxWidth = "1880px";
          if (el.fillHex) pill.style.background = buildBgCss(el.fillHex, el.gradHex);
          pill.style.borderRadius = (el.cornerRadius || 0) + "px";
          pill.style.padding = (el.bgPadY != null ? el.bgPadY : 10) + "px " + (el.bgPadX != null ? el.bgPadX : 24) + "px";
          if (el.borderWidth > 0 && el.borderHex) pill.style.border = el.borderWidth + "px solid " + el.borderHex;
          pill.appendChild(textSpan);
          div.appendChild(pill);
        } else {
          if (el.fillHex) {
            div.style.background = buildBgCss(el.fillHex, el.gradHex);
            div.style.borderRadius = (el.cornerRadius || 0) + "px";
            div.style.padding = (el.bgPadY != null ? el.bgPadY : 6) + "px " + (el.bgPadX != null ? el.bgPadX : 12) + "px";
          }
          if (el.borderWidth > 0 && el.borderHex) div.style.border = el.borderWidth + "px solid " + el.borderHex;
          div.appendChild(textSpan);
        }
      } else if (el.kind === "Image") {
        imgEl = document.createElement("img");
        imgEl.className = "cg-img";
        imgEl.src = el.imageSrc || "";
        imgEl.style.objectFit = el.imageFit === "Cover" ? "cover" : (el.imageFit === "Stretch" ? "fill" : "contain");
        if (el.cornerRadius > 0) imgEl.style.borderRadius = el.cornerRadius + "px";
        div.appendChild(imgEl);
      } else if (el.kind === "Line") {
        const lineColor = el.fillHex || el.borderHex || "#38BDF8";
        const thick = Math.max(1, Math.min(40, el.borderWidth > 0.2 ? el.borderWidth : Math.min(el.h, 24)));
        const bar = document.createElement("div");
        bar.style.position = "absolute";
        bar.style.left = "0";
        bar.style.right = "0";
        bar.style.top = "50%";
        bar.style.transform = "translateY(-50%)";
        bar.style.height = thick + "px";
        bar.style.borderRadius = (thick / 2) + "px";
        bar.style.background = lineColor;
        div.appendChild(bar);
      } else if (el.kind === "Triangle" || el.kind === "Star" || el.kind === "Polygon") {
        const svgNS = "http://www.w3.org/2000/svg";
        const svg = document.createElementNS(svgNS, "svg");
        svg.setAttribute("class", "cg-svg");
        svg.setAttribute("viewBox", "0 0 " + el.w + " " + el.h);
        svg.setAttribute("preserveAspectRatio", "none");
        let fillAttr = el.fillHex || "#F59E0B";
        if (el.gradHex) {
          const gid = "g_" + i;
          const defs = document.createElementNS(svgNS, "defs");
          const lg = document.createElementNS(svgNS, "linearGradient");
          lg.setAttribute("id", gid);
          lg.setAttribute("x1", "0%");
          lg.setAttribute("y1", "0%");
          lg.setAttribute("x2", "100%");
          lg.setAttribute("y2", "0%");
          const s1 = document.createElementNS(svgNS, "stop");
          s1.setAttribute("offset", "0%");
          s1.setAttribute("stop-color", fillAttr);
          const s2 = document.createElementNS(svgNS, "stop");
          s2.setAttribute("offset", "100%");
          s2.setAttribute("stop-color", el.gradHex);
          lg.appendChild(s1);
          lg.appendChild(s2);
          defs.appendChild(lg);
          svg.appendChild(defs);
          fillAttr = "url(#" + gid + ")";
        }
        const poly = document.createElementNS(svgNS, "polygon");
        poly.setAttribute("points", buildPolygonPoints(el));
        poly.setAttribute("fill", fillAttr);
        if (el.borderWidth > 0.2 && el.borderHex) {
          poly.setAttribute("stroke", el.borderHex);
          poly.setAttribute("stroke-width", String(el.borderWidth));
          poly.setAttribute("stroke-linejoin", "round");
        }
        svg.appendChild(poly);
        div.appendChild(svg);
      } else if (el.kind === "ProgressBar") {
        const pct = resolveProgressValue(el);
        const cr = Math.max(0, Math.min(el.cornerRadius || 0, Math.min(el.w, el.h) / 2));
        div.style.background = el.fillHex || "#1E293B";
        div.style.borderRadius = cr + "px";
        div.style.overflow = "hidden";
        if (el.borderWidth > 0.2 && el.borderHex) div.style.border = el.borderWidth + "px solid " + el.borderHex;
        progressFill = document.createElement("div");
        progressFill.style.width = pct + "%";
        progressFill.style.height = "100%";
        progressFill.style.borderRadius = cr + "px";
        progressFill.style.background = buildBgCss(el.borderHex || "#22C55E", el.gradHex);
        div.appendChild(progressFill);
        if (el.progressShowPercent) {
          progressLabel = document.createElement("div");
          progressLabel.style.position = "absolute";
          progressLabel.style.inset = "0";
          progressLabel.style.display = "flex";
          progressLabel.style.alignItems = "center";
          progressLabel.style.justifyContent = "center";
          progressLabel.style.fontFamily = buildFontStack(el.fontFamily);
          progressLabel.style.fontSize = Math.max(10, Math.min(120, Math.min(el.fontSize > 0 ? el.fontSize : 24, el.h * 0.68))) + "px";
          progressLabel.style.fontWeight = "700";
          progressLabel.style.color = el.textColor || "#FFFFFF";
          progressLabel.textContent = Math.round(pct) + "%";
          div.appendChild(progressLabel);
        }
      } else if (el.kind === "Badge") {
        div.style.background = buildBgCss(el.fillHex || "#0F172A", el.gradHex);
        div.style.borderRadius = Math.max(0, Math.min(el.cornerRadius || 0, Math.min(el.w, el.h) / 2)) + "px";
        if (el.borderWidth > 0.2 && el.borderHex) div.style.border = el.borderWidth + "px solid " + el.borderHex;
        if (el.dropShadow) div.style.boxShadow = (el.shadowOffsetX || 3) + "px " + (el.shadowOffsetY || 4) + "px " + Math.max(8, el.shadowBlur || 10) + "px rgba(0,0,0,0.45)";
        div.classList.add("cg-text");
        div.style.alignItems = "center";
        div.style.justifyContent = "flex-start";
        div.style.color = el.textColor || "#FFFFFF";
        div.style.fontFamily = buildFontStack(el.fontFamily);
        div.style.fontSize = el.fontSize + "px";
        div.style.fontWeight = el.bold ? "700" : "400";
        div.style.fontStyle = el.italic ? "italic" : "normal";
        if (el.upperCase) div.style.textTransform = "uppercase";
        const dotD = Math.max(8, Math.min(24, el.h * 0.34));
        const dotPad = Math.max(12, el.h * 0.28);
        const dotGap = Math.max(8, el.h * 0.18);
        div.style.paddingLeft = dotPad + "px";
        div.style.paddingRight = "8px";
        div.style.gap = dotGap + "px";
        const dot = document.createElement("span");
        dot.style.flex = "0 0 auto";
        dot.style.width = dotD + "px";
        dot.style.height = dotD + "px";
        dot.style.borderRadius = "50%";
        dot.style.background = el.textColor || "#FFFFFF";
        dot.style.boxShadow = "0 0 8px 3px " + (el.textColor || "#FFFFFF");
        div.appendChild(dot);
        textSpan = document.createElement("span");
        textSpan.style.flex = "1 1 auto";
        textSpan.style.textAlign = (el.textAlign || "Left").toLowerCase();
        textSpan.textContent = resolveTextValue(el);
        div.appendChild(textSpan);
      } else {
        // Rect, Ellipse
        div.style.background = buildBgCss(el.fillHex || "#0F172A", el.gradHex);
        div.style.borderRadius = el.kind === "Ellipse" ? "50%" : (el.cornerRadius || 0) + "px";
        if (el.borderWidth > 0 && el.borderHex) div.style.border = el.borderWidth + "px solid " + el.borderHex;
        if (el.dropShadow) div.style.boxShadow = (el.shadowOffsetX || 3) + "px " + (el.shadowOffsetY || 4) + "px " + Math.max(8, el.shadowBlur || 10) + "px rgba(0,0,0,0.45)";
      }

      stage.appendChild(div);
      nodes.push({ el, div, textSpan, imgEl, progressFill, progressLabel, maskClip, lastLoopSlide: -1 });
    }
  }

  function applyStandardAnim(node, anim, p, hiddenByDelay) {
    const el = node.el, div = node.div;
    const slideX = Math.min(440, el.w * 0.6 + 80);
    const slideY = Math.min(280, el.h * 0.6 + 64);
    let tx = 0, ty = 0, sc = 1, op = hiddenByDelay ? 0 : el.op;
    let clip = node.maskClip;
    if (!hiddenByDelay && p < 0.999 && anim !== "None") {
      switch (anim) {
        case "Fade": op = el.op * p; break;
        case "SlideLeft": tx = -(1 - p) * slideX; op = el.op * p; break;
        case "SlideRight": tx = (1 - p) * slideX; op = el.op * p; break;
        case "SlideUp": ty = (1 - p) * slideY; op = el.op * p; break;
        case "SlideDown": ty = -(1 - p) * slideY; op = el.op * p; break;
        case "ZoomIn": sc = 0.82 + 0.18 * p; op = el.op * p; break;
        case "WipeLeft": clip = "inset(0 " + ((1 - p) * 100).toFixed(2) + "% 0 0)"; break;
        case "WipeRight": clip = "inset(0 0 0 " + ((1 - p) * 100).toFixed(2) + "%)"; break;
        default: op = el.op * p; break;
      }
    } else if (!hiddenByDelay && anim === "None" && p <= 0.001) {
      op = 0;
    }
    div.style.left = el.x + "px";
    div.style.top = el.y + "px";
    div.style.transform = "translate3d(" + tx.toFixed(2) + "px," + ty.toFixed(2) + "px,0) scale(" + sc.toFixed(4) + ") rotate(" + el.rot + "deg)";
    div.style.opacity = Math.max(0, Math.min(1, op));
    div.style.clipPath = clip || "none";
  }

  function renderFrame(nowMs) {
    if (state === "idle") {
      stage.style.opacity = "0";
      return;
    }

    const elapsedMs = Math.max(0, nowMs - startTimeMs);

    // Refresh live Clock / Timer elements
    for (let i = 0; i < nodes.length; i++) {
      const n = nodes[i];
      if (n.textSpan && (n.el.kind === "Clock" || n.el.kind === "Timer")) {
        n.textSpan.textContent = resolveTextValue(n.el);
      }
    }

    if (CFG.pageType === "Roller" || CFG.pageType === "Crawl") {
      stage.style.opacity = state === "out" ? Math.max(0, 1 - elapsedMs / 350) : "1";
      if (state === "out" && elapsedMs >= 350) { state = "idle"; stage.style.opacity = "0"; return; }
      const speed = CFG.rollerSpeedPxPerSec || 90;
      const dist = (state === "out" ? rollerStopBaseDistPx : 0) + (elapsedMs / 1000) * speed;
      if (state === "in") lastRollerDistPx = dist;
      for (let i = 0; i < nodes.length; i++) {
        const n = nodes[i];
        if (n.el.rollerStatic) continue;
        if (CFG.pageType === "Roller") {
          const travel = (CFG.rollerHeightPx || 2160) + 1080;
          const d = CFG.rollerLoop ? (dist % travel) : Math.min(dist, travel);
          n.div.style.transform = "translate3d(0," + (1080 - d).toFixed(1) + "px,0) rotate(" + n.el.rot + "deg)";
        } else {
          const travel = (CFG.crawlWidthPx || 3840) + 1920;
          const d = CFG.rollerLoop ? (dist % travel) : Math.min(dist, travel);
          n.div.style.transform = "translate3d(" + (1920 - d).toFixed(1) + "px,0,0) rotate(" + n.el.rot + "deg)";
        }
      }
      rafId = requestAnimationFrame(renderFrame);
      return;
    }

    if (CFG.hasTimeline) {
      const dur = Math.max(250, CFG.timelineDurationMs || 5000);
      const hold = (CFG.timelineHoldMs > 0 && CFG.timelineHoldMs < dur) ? CFG.timelineHoldMs : 0;
      const loopStart = (hold > 0 && CFG.timelineLoopStartMs > 0 && CFG.timelineLoopStartMs < hold) ? CFG.timelineLoopStartMs : 0;
      let tMs = 0, fadeMul = 1, vis = true;

      if (state === "in") {
        if (hold > 0) {
          if (loopStart > 0 && elapsedMs > loopStart) {
            tMs = loopStart + ((elapsedMs - loopStart) % Math.max(50, hold - loopStart));
          } else {
            tMs = Math.min(elapsedMs, hold);
          }
        } else if (CFG.timelineLoop) {
          tMs = elapsedMs % dur;
        } else {
          tMs = Math.min(elapsedMs, dur);
        }
        lastInTimeMs = tMs;
      } else {
        if (hold > 0) {
          tMs = hold + elapsedMs;
          if (tMs >= dur) { vis = false; fadeMul = 0; }
        } else {
          tMs = lastInTimeMs;
          fadeMul = Math.max(0, 1 - elapsedMs / 350);
          vis = fadeMul > 0.001;
        }
      }

      if (!vis) {
        state = "idle";
        stage.style.opacity = "0";
        return;
      }

      stage.style.opacity = "1";
      for (let i = 0; i < nodes.length; i++) {
        const n = nodes[i], el = n.el, div = n.div;
        if (el.keyframes && el.keyframes.length > 0) {
          const pose = evalPose(el, tMs);
          div.style.left = pose.x.toFixed(2) + "px";
          div.style.top = pose.y.toFixed(2) + "px";
          div.style.width = pose.w.toFixed(2) + "px";
          div.style.height = pose.h.toFixed(2) + "px";
          div.style.transform = "rotate(" + pose.rot.toFixed(2) + "deg)";
          div.style.opacity = Math.max(0, Math.min(1, pose.op * fadeMul));
        } else {
          div.style.opacity = Math.max(0, Math.min(1, el.op * fadeMul));
        }
      }

      rafId = requestAnimationFrame(renderFrame);
      return;
    }

    // Standard per-element / page animation (with Multi-Page step support)
    stage.style.opacity = "1";
    let allOutDone = (state === "out");
    for (let i = 0; i < nodes.length; i++) {
      const n = nodes[i], el = n.el;
      const dur = Math.max(150, el.animDurMs || CFG.animDurMs || 450);
      const delay = state === "in" ? (el.animDelayMs || 0) : 0;

      if (CFG.isMultiPage && typeof el.stepIndex === "number" && el.stepIndex >= 0) {
        if (state === "out") {
          if (el.stepIndex !== activeMultiStep) {
            applyStandardAnim(n, "None", 0, true);
            continue;
          }
        } else if (el.stepIndex !== activeMultiStep) {
          if (el.stepIndex === prevMultiStep && prevMultiStep !== activeMultiStep && stepChangeMs > 0) {
            const outElapsed = Math.max(0, nowMs - stepChangeMs);
            const rawOutT = Math.max(0, Math.min(1, outElapsed / dur));
            const outP = 1 - ease(rawOutT, el.easing || CFG.easing);
            applyStandardAnim(n, el.animOut, outP, false);
          } else {
            applyStandardAnim(n, "None", 0, true);
          }
          continue;
        } else if (stepChangeMs > startTimeMs) {
          const stepElapsed = Math.max(0, nowMs - stepChangeMs);
          const stepHidden = stepElapsed < delay;
          const stepLocal = Math.max(0, stepElapsed - delay);
          const rawInT = Math.max(0, Math.min(1, stepLocal / dur));
          const inP = el.animIn === "None" ? (stepHidden ? 0 : 1) : ease(rawInT, el.easing || CFG.easing);
          applyStandardAnim(n, el.animIn, inP, stepHidden);
          continue;
        }
      }

      const hiddenByDelay = (state === "in" && elapsedMs < delay);
      const localElapsed = Math.max(0, elapsedMs - delay);

      if (state === "in" && el.loopSec >= 1.0 && !hiddenByDelay) {
        const cycleMs = el.loopSec * 1000;
        const effDur = Math.max(150, Math.min(dur, Math.min(2000, el.loopSec * 400)));
        if (localElapsed < effDur) {
          const rawT = Math.max(0, Math.min(1, localElapsed / effDur));
          const p = el.animIn === "None" ? 1 : ease(rawT, el.easing || CFG.easing);
          applyStandardAnim(n, el.animIn, p, false);
        } else {
          const tAfterIn = localElapsed - effDur;
          const cycleNum = Math.floor(tAfterIn / cycleMs);
          const inCycle = tAfterIn - cycleNum * cycleMs;
          if (n.textSpan && (el.kind === "Text" || el.kind === "Badge")) {
            const wantSlide = slideStep + cycleNum;
            if (n.lastLoopSlide !== wantSlide) {
              n.lastLoopSlide = wantSlide;
              n.textSpan.textContent = resolveTextValue(el, wantSlide);
            }
          }
          const outStart = cycleMs - effDur;
          if (cycleNum > 0 && inCycle < effDur) {
            const p = ease(Math.max(0, Math.min(1, inCycle / effDur)), el.easing || CFG.easing);
            applyStandardAnim(n, el.animIn, p, false);
          } else if (inCycle >= outStart) {
            const p = 1 - ease(Math.max(0, Math.min(1, (inCycle - outStart) / effDur)), el.easing || CFG.easing);
            applyStandardAnim(n, el.animOut, p, false);
          } else {
            applyStandardAnim(n, el.animIn, 1, false);
          }
        }
        continue;
      }

      const activeAnim = state === "in" ? el.animIn : el.animOut;
      if (activeAnim === "None") {
        const p = state === "in" ? (hiddenByDelay ? 0 : 1) : 0;
        applyStandardAnim(n, "None", p, hiddenByDelay);
        continue;
      }

      const rawT = Math.max(0, Math.min(1, localElapsed / dur));
      const e = ease(rawT, el.easing || CFG.easing);
      const p = state === "in" ? e : (1 - e);
      if (state === "out" && rawT < 1) allOutDone = false;
      applyStandardAnim(n, activeAnim, p, hiddenByDelay);
    }

    if (allOutDone) {
      state = "idle";
      stage.style.opacity = "0";
      return;
    }
    rafId = requestAnimationFrame(renderFrame);
  }

  function applyUpdatedFields() {
    for (let i = 0; i < nodes.length; i++) {
      const n = nodes[i];
      if (n.textSpan) {
        n.lastLoopSlide = -1;
        n.textSpan.textContent = resolveTextValue(n.el);
      } else if (n.imgEl) {
        const directKey = n.el.fieldKey ? fieldValues[n.el.fieldKey.toLowerCase()] : undefined;
        const nameKey = n.el.name ? fieldValues[n.el.name.toLowerCase()] : undefined;
        const nextSrc = directKey !== undefined ? directKey : nameKey;
        if (nextSrc) {
          n.imgEl.style.objectFit = "fill";
          n.imgEl.src = nextSrc;
        }
      } else if (n.progressFill) {
        const pct = resolveProgressValue(n.el);
        n.progressFill.style.width = pct + "%";
        if (n.progressLabel) n.progressLabel.textContent = Math.round(pct) + "%";
      }
    }
  }

  // ==================== CASPARCG STANDARD LIFECYCLE HOOKS ====================
  window.update = function (raw) {
    if (!raw) return;
    try {
      if (typeof raw === "object") {
        Object.keys(raw).forEach(k => { fieldValues[k.toLowerCase()] = String(raw[k] ?? ""); });
      } else if (typeof raw === "string") {
        const trimmed = raw.trim();
        if (trimmed.startsWith("{")) {
          const obj = JSON.parse(trimmed);
          Object.keys(obj).forEach(k => { fieldValues[k.toLowerCase()] = String(obj[k] ?? ""); });
        } else if (trimmed.startsWith("<")) {
          const doc = new DOMParser().parseFromString(trimmed, "text/xml");
          const comps = doc.getElementsByTagName("componentData");
          for (let i = 0; i < comps.length; i++) {
            const cid = comps[i].getAttribute("id");
            const dataEl = comps[i].getElementsByTagName("data")[0];
            if (cid && dataEl) {
              fieldValues[cid.toLowerCase()] = dataEl.getAttribute("value") || "";
            }
          }
        }
      }
      applyUpdatedFields();
    } catch (err) {
      console.error("CasparCG update() parse error:", err);
    }
  };

  window.play = function () {
    cancelAnimationFrame(rafId);
    timerStartEpochMs = performance.now();
    lastRollerDistPx = 0;
    rollerStopBaseDistPx = 0;
    activeMultiStep = 0;
    prevMultiStep = -1;
    stepChangeMs = 0;
    state = "in";
    startTimeMs = performance.now();
    rafId = requestAnimationFrame(renderFrame);
  };

  window.stop = function () {
    if (state === "idle") return;
    cancelAnimationFrame(rafId);
    rollerStopBaseDistPx = lastRollerDistPx;
    state = "out";
    startTimeMs = performance.now();
    rafId = requestAnimationFrame(renderFrame);
  };

  window.next = function () {
    if (CFG.isMultiPage && CFG.multiPageStepCount > 1) {
      prevMultiStep = activeMultiStep;
      activeMultiStep = (activeMultiStep + 1) % CFG.multiPageStepCount;
      stepChangeMs = performance.now();
      return;
    }
    slideStep++;
    applyUpdatedFields();
  };

  buildDom();

  // Standalone browser preview helpers (inert inside CasparCG unless ?preview=1 is passed)
  if (/[?&](preview|play)=1/i.test(window.location.search)) {
    window.play();
  }
  window.addEventListener("keydown", function (e) {
    if (e.code === "Space") { e.preventDefault(); if (state === "in") window.stop(); else window.play(); }
    else if (e.key === "n" || e.key === "N") { window.next(); }
  });
})();
</script>
</body>
</html>
""";
        }

        private static List<double>? ParsePathPoints(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var pts = new List<double>();
            foreach (var pair in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var xy = pair.Split(',');
                if (xy.Length == 2 &&
                    double.TryParse(xy[0].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double px) &&
                    double.TryParse(xy[1].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double py))
                {
                    pts.Add(Math.Round(px, 4));
                    pts.Add(Math.Round(py, 4));
                }
            }
            return pts.Count >= 6 ? pts : null;
        }

        private static string ResolveImageForHtml(string pathOrUrl)
        {
            if (string.IsNullOrWhiteSpace(pathOrUrl)) return "";
            if (pathOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                pathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                pathOrUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return pathOrUrl;
            }
            if (!File.Exists(pathOrUrl)) return "";
            try
            {
                byte[] bytes = File.ReadAllBytes(pathOrUrl);
                string ext = Path.GetExtension(pathOrUrl).ToLowerInvariant();
                string mime = ext switch
                {
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".gif" => "image/gif",
                    ".webp" => "image/webp",
                    ".svg" => "image/svg+xml",
                    _ => "image/png"
                };
                return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
            }
            catch
            {
                return "";
            }
        }
    }
}

