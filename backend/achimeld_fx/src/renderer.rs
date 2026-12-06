use image::{Rgba, RgbaImage};
use serde_json::Value;
fn num(v: &Value, key: &str, default: f64) -> f64 {
    v[key].as_f64().filter(|v| v.is_finite()).unwrap_or(default)
}
pub fn rgba(text: &str) -> Result<Rgba<u8>, String> {
    let text = text.strip_prefix('#').ok_or("Colors must begin with #")?;
    let bytes = hex_color(text)?;
    match bytes.as_slice() {
        [r, g, b] => Ok(Rgba([*r, *g, *b, 255])),
        [a, r, g, b] => Ok(Rgba([*r, *g, *b, *a])),
        _ => Err("Colors require RGB or ARGB hexadecimal values".into()),
    }
}
fn hex_color(value: &str) -> Result<Vec<u8>, String> {
    if ![6, 8].contains(&value.len()) || !value.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Err("Invalid color length".into());
    }
    (0..value.len())
        .step_by(2)
        .map(|i| u8::from_str_radix(&value[i..i + 2], 16).map_err(|_| "Invalid color".into()))
        .collect()
}
pub(crate) fn bilinear(image: &RgbaImage, x: f64, y: f64) -> Rgba<u8> {
    let (left, top) = (x.floor() as i64, y.floor() as i64);
    let (fx, fy) = (x - x.floor(), y - y.floor());
    let mut alpha = 0.0;
    let mut rgb = [0.0; 3];
    for dy in 0..2 {
        for dx in 0..2 {
            let (sx, sy) = (left + dx, top + dy);
            if sx < 0 || sy < 0 || sx >= i64::from(image.width()) || sy >= i64::from(image.height())
            {
                continue;
            }
            let pixel = image.get_pixel(sx as u32, sy as u32);
            let weight = if dx == 0 { 1.0 - fx } else { fx } * if dy == 0 { 1.0 - fy } else { fy };
            let coverage = f64::from(pixel[3]) * weight;
            alpha += coverage;
            for i in 0..3 {
                rgb[i] += f64::from(pixel[i]) * coverage;
            }
        }
    }
    if alpha <= 0.0 {
        return Rgba([0; 4]);
    }
    Rgba([
        (rgb[0] / alpha).round() as u8,
        (rgb[1] / alpha).round() as u8,
        (rgb[2] / alpha).round() as u8,
        alpha.round() as u8,
    ])
}
pub(crate) fn sample_gradient(stops: &[(f64, Rgba<u8>)], t: f64) -> Rgba<u8> {
    if t <= stops[0].0 {
        return stops[0].1;
    }
    for pair in stops.windows(2) {
        if t <= pair[1].0 {
            let p = ((t - pair[0].0) / (pair[1].0 - pair[0].0).max(f64::EPSILON)).clamp(0.0, 1.0);
            return Rgba(std::array::from_fn(|i| {
                (f64::from(pair[0].1[i]) + (f64::from(pair[1].1[i]) - f64::from(pair[0].1[i])) * p)
                    .round() as u8
            }));
        }
    }
    stops.last().map(|s| s.1).unwrap_or(Rgba([0; 4]))
}
pub(crate) fn composite(target: &mut RgbaImage, source: &RgbaImage, opacity: f64, mode: &str) {
    for (dst, src) in target.pixels_mut().zip(source.pixels()) {
        let a = f64::from(src[3]) / 255.0 * opacity;
        let b = f64::from(dst[3]) / 255.0;
        let out = a + b * (1.0 - a);
        if out <= 0.0 {
            continue;
        }
        let blended = crate::blending::pixels(*src, *dst, mode);
        for i in 0..3 {
            let s = f64::from(src[i]) / 255.0;
            let d = f64::from(dst[i]) / 255.0;
            let blend = blended[i];
            dst[i] = (((s * (1.0 - b) + blend * b) * a + d * b * (1.0 - a)) / out * 255.0)
                .round()
                .clamp(0.0, 255.0) as u8;
        }
        dst[3] = (out * 255.0).round() as u8;
    }
}
pub(crate) fn check_blend_mode(mode: &str) -> Result<(), String> {
    if matches!(
        mode,
        "Normal"
            | "Multiply"
            | "Screen"
            | "Overlay"
            | "Darken"
            | "Lighten"
            | "Add"
            | "Difference"
            | "Color"
            | "Hue"
            | "Saturation"
            | "Luminosity"
            | "Soft Light"
            | "Hard Light"
            | "Color Dodge"
            | "Color Burn"
            | "Exclusion"
    ) {
        Ok(())
    } else {
        Err(format!("Unsupported blend mode: {mode}"))
    }
}
pub(crate) fn blend(s: f64, d: f64, mode: &str) -> f64 {
    match mode {
        "Exclusion" => s + d - 2.0 * s * d,
        "Hard Light" => {
            if s <= 0.5 {
                2.0 * s * d
            } else {
                1.0 - 2.0 * (1.0 - s) * (1.0 - d)
            }
        }
        "Soft Light" => {
            if s <= 0.5 {
                d - (1.0 - 2.0 * s) * d * (1.0 - d)
            } else {
                let curve = if d <= 0.25 {
                    ((16.0 * d - 12.0) * d + 4.0) * d
                } else {
                    d.sqrt()
                };
                d + (2.0 * s - 1.0) * (curve - d)
            }
        }
        "Color Dodge" => {
            if d == 0.0 {
                0.0
            } else if s == 1.0 {
                1.0
            } else {
                (d / (1.0 - s)).min(1.0)
            }
        }
        "Color Burn" => {
            if d == 1.0 {
                1.0
            } else if s == 0.0 {
                0.0
            } else {
                1.0 - ((1.0 - d) / s).min(1.0)
            }
        }
        "Multiply" => s * d,
        "Screen" => 1.0 - (1.0 - s) * (1.0 - d),
        "Overlay" => {
            if d < 0.5 {
                2.0 * s * d
            } else {
                1.0 - 2.0 * (1.0 - s) * (1.0 - d)
            }
        }
        "Darken" => s.min(d),
        "Lighten" => s.max(d),
        "Add" => (s + d).min(1.0),
        "Difference" => (s - d).abs(),
        _ => s,
    }
}
pub(crate) fn gradient_stops(gradient: &Value) -> Result<Vec<(f64, Rgba<u8>)>, String> {
    let mut stops = gradient["stops"]
        .as_array()
        .ok_or("Gradient has no stops")?
        .iter()
        .map(|s| {
            Ok((
                num(s, "offset", 0.0),
                rgba(s["colorHex"].as_str().unwrap_or("#FFFFFFFF"))?,
            ))
        })
        .collect::<Result<Vec<_>, String>>()?;
    if stops.is_empty() {
        return Err("Gradient has no stops".into());
    }
    stops.sort_by(|a, b| a.0.total_cmp(&b.0));
    Ok(stops)
}
pub(crate) fn gradient_map(
    image: &mut RgbaImage,
    gradient: &Value,
    opacity: f64,
    mode: &str,
) -> Result<(), String> {
    check_blend_mode(mode)?;
    let lookup = gradient_lookup(gradient)?;
    for pixel in image.pixels_mut() {
        if pixel[3] == 0 {
            continue;
        }
        let input = match gradient["inputChannel"].as_str().unwrap_or("RGB") {
            "Red" => f64::from(pixel[0]),
            "Green" => f64::from(pixel[1]),
            "Blue" => f64::from(pixel[2]),
            _ => {
                0.2126 * f64::from(pixel[0])
                    + 0.7152 * f64::from(pixel[1])
                    + 0.0722 * f64::from(pixel[2])
            }
        };
        let mapped = lookup[input.round().clamp(0.0, 255.0) as usize];
        let amount = opacity.clamp(0.0, 1.0) * f64::from(mapped[3]) / 255.0;
        let blended = crate::blending::pixels(mapped, *pixel, mode);
        for i in 0..3 {
            let base = f64::from(pixel[i]) / 255.0;
            pixel[i] = ((base * (1.0 - amount) + blended[i] * amount) * 255.0).round() as u8;
        }
    }
    Ok(())
}
pub(crate) fn gradient_lookup(gradient: &Value) -> Result<[Rgba<u8>; 256], String> {
    let stops = gradient_stops(gradient)?;
    Ok(std::array::from_fn(|i| {
        sample_gradient(&stops, i as f64 / 255.0)
    }))
}
