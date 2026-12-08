// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using DisCatSharp.Entities;

using SkiaSharp;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal static class ShowcasePaletteArtwork
{
	internal const string FileName = "transformation-card.png";

	// Outlines traced against the 660 × 440 preview of palette-base.png.
	private const string RibbonOutline = "M 307 216 C 296 218 290 215 288 208 C 285 200 285 190 288 180 C 290 174 294 168 298 166 C 313 165 330 173 340 183 Q 344 188 347 191 C 351 190 355 193 360 192 C 368 183 385 171 395 170 Q 400 169 403 175 C 405 182 405 191 407 198 Q 411 205 406 209 C 402 215 397 217 391 217 C 400 223 412 231 417 237 Q 405 236 400 239 C 395 248 387 255 381 259 C 375 244 367 226 358 210 Q 354 211 349 208 C 345 224 335 240 329 259 C 323 256 316 250 310 242 Q 308 239 305 241 L 287 242 Q 293 229 307 216 Z";
	private const string GemOutline = "M 199 16 C 213 19 219 34 216 50 C 214 69 202 86 186 88 C 171 89 162 78 163 61 C 163 41 176 20 191 17 Q 196 15 199 16 Z";

	private sealed record Template(int Width, int Height, SKColor[] Pixels, SKColor[] RibbonMask, SKColor[] GemMask);
	private static readonly Lazy<Template> s_template = new(LoadTemplate);

	internal static MemoryStream Render(DiscordColor ribbon, DiscordColor? gem)
	{
		var template = s_template.Value;
		var pixels = (SKColor[])template.Pixels.Clone();
		var ribbonColor = ToSkColor(ribbon);
		var gemColor = gem is { } selected ? ToSkColor(selected) : (SKColor?)null;
		for (var i = 0; i < pixels.Length; i++)
		{
			if (template.RibbonMask[i].Alpha is > 0 and var ribbonCoverage)
				pixels[i] = Tint(pixels[i], ribbonColor, ribbonCoverage, midpoint: 143);
			if (gemColor is { } tint && template.GemMask[i].Alpha is > 0 and var gemCoverage)
				pixels[i] = Tint(pixels[i], tint, gemCoverage, midpoint: 222);
		}

		using var bitmap = new SKBitmap(template.Width, template.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
		bitmap.Pixels = pixels;
		using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
		return new(png.ToArray(), writable: false);
	}

	private static SKColor Tint(SKColor original, SKColor color, byte coverage, int midpoint)
	{
		// Transfer the source shadows and highlights without carrying over the original hue.
		var luminance = (54 * original.Red + 183 * original.Green + 19 * original.Blue) / 256f;
		var shade = (luminance - midpoint) / (luminance < midpoint ? midpoint : 255 - midpoint);
		byte Blend(byte source, byte target)
		{
			var shaded = target + shade * (shade < 0 ? target : (255 - target) * 0.35f);
			return (byte)Math.Clamp(MathF.Round(source + (shaded - source) * (coverage / 255f)), 0, 255);
		}
		return new(Blend(original.Red, color.Red), Blend(original.Green, color.Green), Blend(original.Blue, color.Blue));
	}

	private static SKColor ToSkColor(DiscordColor color)
		=> new((byte)(color.Value >> 16), (byte)(color.Value >> 8), (byte)color.Value);

	private static Template LoadTemplate()
	{
		using var stream = ShowcaseMessages.OpenArtwork("palette-base.png");
		using var bitmap = SKBitmap.Decode(stream) ?? throw new InvalidOperationException("The palette base artwork could not be decoded.");
		return new(bitmap.Width, bitmap.Height, bitmap.Pixels, Mask(bitmap.Width, bitmap.Height, RibbonOutline), Mask(bitmap.Width, bitmap.Height, GemOutline));
	}

	private static SKColor[] Mask(int width, int height, string outline)
	{
		using var bitmap = new SKBitmap(width, height);
		using var canvas = new SKCanvas(bitmap);
		canvas.Clear(SKColors.Transparent);
		canvas.Scale(width / 660f, height / 440f);
		using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
		using var path = SKPath.ParseSvgPathData(outline) ?? throw new InvalidOperationException("Invalid palette artwork mask.");
		canvas.DrawPath(path, paint);
		canvas.Flush();
		return bitmap.Pixels;
	}
}
