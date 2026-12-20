//! Windows OCR (WinRT `Windows.Media.Ocr`) — real Vietnamese/English recognition with no
//! external engine/tessdata to bundle. Used by Screen Tools (Phase 6).
//!
//! Any failure (OCR not present, language pack missing, decode error) returns Err so the UI
//! reports it honestly rather than faking text (plan §4.9, §8).

/// Write an RGBA byte buffer out as a 32-bit BMP so the WinRT decoder can read it.
/// (No `image` dependency needed; BMP is trivial and Windows decodes it fine.)
pub fn write_rgba_as_bmp(path: &std::path::Path, rgba: &[u8], width: u32, height: u32) -> Result<(), String> {
    let w = width as i32;
    let h = height as i32;
    let row_bytes = width as usize * 4;
    let pixel_data = row_bytes * height as usize;
    if rgba.len() < pixel_data {
        return Err("rgba buffer too small for dimensions".into());
    }
    let file_size = 14 + 40 + pixel_data;

    let mut out: Vec<u8> = Vec::with_capacity(file_size);
    // BITMAPFILEHEADER
    out.extend_from_slice(b"BM");
    out.extend_from_slice(&(file_size as u32).to_le_bytes());
    out.extend_from_slice(&0u32.to_le_bytes()); // reserved
    out.extend_from_slice(&54u32.to_le_bytes()); // pixel data offset
    // BITMAPINFOHEADER
    out.extend_from_slice(&40u32.to_le_bytes());
    out.extend_from_slice(&w.to_le_bytes());
    out.extend_from_slice(&h.to_le_bytes()); // positive => bottom-up
    out.extend_from_slice(&1u16.to_le_bytes()); // planes
    out.extend_from_slice(&32u16.to_le_bytes()); // bpp
    out.extend_from_slice(&0u32.to_le_bytes()); // BI_RGB
    out.extend_from_slice(&(pixel_data as u32).to_le_bytes());
    out.extend_from_slice(&0u32.to_le_bytes()); // x ppm
    out.extend_from_slice(&0u32.to_le_bytes()); // y ppm
    out.extend_from_slice(&0u32.to_le_bytes()); // colors used
    out.extend_from_slice(&0u32.to_le_bytes()); // important

    // Pixel data, bottom-up, BGRA.
    for y in (0..height).rev() {
        for x in 0..width {
            let i = (y as usize * width as usize + x as usize) * 4;
            let r = rgba[i];
            let g = rgba[i + 1];
            let b = rgba[i + 2];
            let a = rgba[i + 3];
            out.extend_from_slice(&[b, g, r, a]);
        }
    }

    std::fs::write(path, out).map_err(|e| e.to_string())
}

#[cfg(windows)]
mod imp {
    use windows::core::HSTRING;
    use windows::Graphics::Imaging::BitmapDecoder;
    use windows::Media::Ocr::OcrEngine;
    use windows::Storage::{FileAccessMode, StorageFile};
    use windows::Win32::System::WinRT::{RoInitialize, RO_INIT_MULTITHREADED};

    fn ensure_winrt() {
        unsafe {
            // Ignore the result: S_FALSE means already initialised on this thread.
            let _ = RoInitialize(RO_INIT_MULTITHREADED);
        }
    }

    /// Recognise text in an image file using the given language tag ("vi", "en", …).
    pub fn ocr_file(path: &str, lang: &str) -> Result<String, String> {
        ensure_winrt();
        let hp = HSTRING::from(path);
        let file = StorageFile::GetFileFromPathAsync(&hp)
            .map_err(|e| format!("GetFileFromPathAsync: {e}"))?
            .get()
            .map_err(|e| format!("get file: {e}"))?;
        let stream = file
            .OpenAsync(FileAccessMode::Read)
            .map_err(|e| format!("OpenAsync: {e}"))?
            .get()
            .map_err(|e| format!("open stream: {e}"))?;
        let decoder = BitmapDecoder::CreateAsync(&stream)
            .map_err(|e| format!("BitmapDecoder: {e}"))?
            .get()
            .map_err(|e| format!("decode: {e}"))?;
        let bitmap = decoder
            .GetSoftwareBitmapAsync()
            .map_err(|e| format!("GetSoftwareBitmapAsync: {e}"))?
            .get()
            .map_err(|e| format!("bitmap: {e}"))?;

        let hl = HSTRING::from(lang);
        let language = windows::Globalization::Language::CreateLanguage(&hl)
            .map_err(|e| format!("Language: {e}"))?;
        let engine = OcrEngine::TryCreateFromLanguage(&language)
            .map_err(|e| format!("OcrEngine (language '{lang}' pack not installed?): {e}"))?;

        let result = engine
            .RecognizeAsync(&bitmap)
            .map_err(|e| format!("RecognizeAsync: {e}"))?
            .get()
            .map_err(|e| format!("recognize: {e}"))?;
        let text = result.Text().map_err(|e| e.to_string())?;
        Ok(text.to_string())
    }

    /// Languages the OS can OCR (real, from the system).
    pub fn available_languages() -> Vec<String> {
        ensure_winrt();
        match OcrEngine::AvailableRecognizerLanguages() {
            Ok(v) => (0..v.Size().unwrap_or(0))
                .filter_map(|i| v.GetAt(i).ok())
                .filter_map(|l| l.LanguageTag().ok())
                .map(|t| t.to_string())
                .collect(),
            Err(_) => Vec::new(),
        }
    }
}

#[cfg(not(windows))]
mod imp {
    pub fn ocr_file(_path: &str, _lang: &str) -> Result<String, String> {
        Err("OCR is only implemented on Windows".into())
    }
    pub fn available_languages() -> Vec<String> {
        Vec::new()
    }
}

pub use imp::*;
