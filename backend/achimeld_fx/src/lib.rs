//! Cuttr adapter around Achimeld's raster effect renderer (Apache-2.0).
mod blending;
mod effects;
mod renderer;
mod spatial_effects;

mod diagnostics {
    pub struct Operation;
    impl Operation {
        pub fn begin(_: &str) -> Self { Self }
        pub fn checkpoint(&self, _: &str) {}
        pub fn finish(&self, _: &str) {}
    }
    pub fn effect_kind(kind: &str) -> &str { kind }
}

use std::slice;
use image::RgbaImage;
use serde_json::Value;

/// Apply an ordered stack to a caller-owned RGBA8 buffer.
/// The Python bridge supplies buffers of exactly the lengths passed here.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cuttr_apply_fx(
    pixels: *mut u8, length: usize, width: u32, height: u32, json: *const u8, json_len: usize,
) -> i32 {
    if pixels.is_null() || json.is_null() || width == 0 || height == 0 ||
        u64::from(width)*u64::from(height)*4 != length as u64 { return 1; }
    let result = std::panic::catch_unwind(|| -> Result<(), String> {
        let stack: Value = serde_json::from_slice(unsafe { slice::from_raw_parts(json, json_len) })
            .map_err(|e| e.to_string())?;
        let buffer = unsafe { slice::from_raw_parts_mut(pixels, length) };
        let source = RgbaImage::from_raw(width, height, buffer.to_vec()).ok_or("invalid size")?;
        let image = effects::apply(source, &stack, width, height, &|| false, None)?;
        buffer.copy_from_slice(image.as_raw());
        Ok(())
    });
    match result { Ok(Ok(())) => 0, _ => 2 }
}
