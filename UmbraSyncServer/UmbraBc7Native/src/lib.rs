//! Encodeur BC7 appelé par `Bc7NativeEncoder` (UmbraSyncStaticFilesServer).
//!
//! Entrée : pixels B,G,R,A (ordre des .tex FFXIV). Sortie : mips BC7 concaténés, du plus grand au plus petit.
//! Les noyaux SIMD viennent de l'ISPC Texture Compressor d'Intel, via `intel_tex_2`.

use std::borrow::Cow;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::Mutex;

use intel_tex_2::bc7;

/// À incrémenter avec `Bc7NativeEncoder.AbiVersion` à chaque changement de signature.
const ABI_VERSION: u32 = 1;

const OK: i32 = 0;
const ERR_ARGUMENT: i32 = -1;
const ERR_INPUT_SIZE: i32 = -2;
const ERR_OUTPUT_SIZE: i32 = -3;
const ERR_PANIC: i32 = -4;

/// Lignes de texels par tâche (multiple de 4).
const ROWS_PER_JOB: usize = 32;
const MAX_THREADS: usize = 256;

struct Mip<'a> {
    width: usize,
    height: usize,
    pixels: Cow<'a, [u8]>,
}

struct Job<'a> {
    pixels: &'a [u8],
    width: usize,
    height: usize,
    out: &'a mut [u8],
}

fn padded(size: usize) -> usize {
    size.div_ceil(4) * 4
}

/// Un bloc BC7 code 4 × 4 texels en 16 octets, soit un octet par texel une fois les bords complétés.
fn mip_bytes(width: usize, height: usize) -> usize {
    padded(width) * padded(height)
}

fn half(mip: &Mip) -> Mip<'static> {
    let (width, height) = ((mip.width / 2).max(1), (mip.height / 2).max(1));
    let stride = mip.width * 4;
    let mut pixels = Vec::with_capacity(width * height * 4);
    for y in 0..height {
        let top = (y * 2).min(mip.height - 1) * stride;
        let bottom = (y * 2 + 1).min(mip.height - 1) * stride;
        for x in 0..width {
            let left = (x * 2).min(mip.width - 1) * 4;
            let right = (x * 2 + 1).min(mip.width - 1) * 4;
            for c in 0..4 {
                let sum: u32 = [top + left, top + right, bottom + left, bottom + right]
                    .iter()
                    .map(|&o| u32::from(mip.pixels[o + c]))
                    .sum();
                pixels.push(((sum + 2) / 4) as u8);
            }
        }
    }
    Mip { width, height, pixels: Cow::Owned(pixels) }
}

/// Complète aux multiples de 4 en répétant le dernier texel de chaque bord.
fn pad(mip: Mip) -> Mip {
    let (width, height) = (padded(mip.width), padded(mip.height));
    if (width, height) == (mip.width, mip.height) {
        return mip;
    }
    let mut pixels = Vec::with_capacity(width * height * 4);
    for y in 0..height {
        for x in 0..width {
            let o = (y.min(mip.height - 1) * mip.width + x.min(mip.width - 1)) * 4;
            pixels.extend_from_slice(&mip.pixels[o..o + 4]);
        }
    }
    Mip { width, height, pixels: Cow::Owned(pixels) }
}

fn run(job: Job, ignore_alpha: bool, rgba: &mut Vec<u8>) {
    rgba.clear();
    rgba.extend_from_slice(job.pixels);
    for p in rgba.chunks_exact_mut(4) {
        p.swap(0, 2);
        if ignore_alpha {
            p[3] = 255;
        }
    }
    let surface = intel_tex_2::RgbaSurface {
        data: rgba,
        width: job.width as u32,
        height: job.height as u32,
        stride: (job.width * 4) as u32,
    };
    // Profil alpha même pour une texture opaque : le profil opaque ignore l'erreur d'alpha
    // et rend jusqu'à un quart des texels à 254 au lieu de 255.
    bc7::compress_blocks_into(&bc7::alpha_basic_settings(), &surface, job.out);
}

fn encode(
    bgra: &[u8],
    width: usize,
    height: usize,
    ignore_alpha: bool,
    mip_count: usize,
    threads: usize,
    out: &mut [u8],
) -> i32 {
    if width == 0 || height == 0 || width > 0xFFFF || height > 0xFFFF || !(1..=16).contains(&mip_count) {
        return ERR_ARGUMENT;
    }
    if bgra.len() != width * height * 4 {
        return ERR_INPUT_SIZE;
    }
    let expected: usize = (0..mip_count)
        .map(|i| mip_bytes((width >> i).max(1), (height >> i).max(1)))
        .sum();
    if out.len() != expected {
        return ERR_OUTPUT_SIZE;
    }

    let mut mips = vec![Mip { width, height, pixels: Cow::Borrowed(bgra) }];
    while mips.len() < mip_count {
        let next = half(&mips[mips.len() - 1]);
        mips.push(next);
    }
    let mips: Vec<Mip> = mips.into_iter().map(pad).collect();

    let mut jobs = Vec::new();
    let mut rest = out;
    for mip in &mips {
        let mut top = 0;
        while top < mip.height {
            let rows = ROWS_PER_JOB.min(mip.height - top);
            let (job_out, tail) = rest.split_at_mut(mip.width * rows);
            rest = tail;
            jobs.push(Job {
                pixels: &mip.pixels[top * mip.width * 4..(top + rows) * mip.width * 4],
                width: mip.width,
                height: rows,
                out: job_out,
            });
            top += rows;
        }
    }

    let threads = threads.clamp(1, MAX_THREADS).min(jobs.len());
    let queue = Mutex::new(jobs.into_iter());
    let next = || queue.lock().unwrap_or_else(|e| e.into_inner()).next();
    let worker = || {
        let mut rgba = Vec::new();
        while let Some(job) = next() {
            run(job, ignore_alpha, &mut rgba);
        }
    };
    std::thread::scope(|scope| {
        for _ in 1..threads {
            // Sans thread disponible, le thread appelant traite toute la file.
            if std::thread::Builder::new().spawn_scoped(scope, worker).is_err() {
                break;
            }
        }
        worker();
    });
    OK
}

#[no_mangle]
pub extern "C" fn umbra_bc7_abi_version() -> u32 {
    ABI_VERSION
}

/// Encode `mip_count` mips. `out_len` doit valoir exactement la somme des tailles BC7 de ces mips.
/// Renvoie 0, ou un code négatif ; `out` est alors indéterminé.
///
/// # Safety
/// `bgra` désigne `bgra_len` octets lisibles, `out` désigne `out_len` octets accessibles en écriture,
/// et les deux zones ne se recouvrent pas.
#[no_mangle]
pub unsafe extern "C" fn umbra_bc7_encode(
    bgra: *const u8,
    bgra_len: usize,
    width: u32,
    height: u32,
    ignore_alpha: i32,
    mip_count: u32,
    threads: u32,
    out: *mut u8,
    out_len: usize,
) -> i32 {
    if bgra.is_null() || out.is_null() || bgra_len > isize::MAX as usize || out_len > isize::MAX as usize {
        return ERR_ARGUMENT;
    }
    let input = std::slice::from_raw_parts(bgra, bgra_len);
    let output = std::slice::from_raw_parts_mut(out, out_len);
    catch_unwind(AssertUnwindSafe(|| {
        encode(input, width as usize, height as usize, ignore_alpha != 0, mip_count as usize, threads as usize, output)
    }))
    .unwrap_or(ERR_PANIC)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn pattern(width: usize, height: usize) -> Vec<u8> {
        (0..width * height)
            .flat_map(|i| {
                let (x, y) = (i % width, i / width);
                [(x * 3) as u8, (y * 5) as u8, (x ^ y) as u8, (x + y) as u8]
            })
            .collect()
    }

    fn output(width: usize, height: usize, mips: usize) -> Vec<u8> {
        vec![0; (0..mips).map(|i| mip_bytes((width >> i).max(1), (height >> i).max(1))).sum()]
    }

    #[test]
    fn meme_resultat_quel_que_soit_le_nombre_de_threads() {
        let src = pattern(256, 132);
        let mut one = output(256, 132, 9);
        let mut many = one.clone();
        assert_eq!(encode(&src, 256, 132, false, 9, 1, &mut one), OK);
        assert_eq!(encode(&src, 256, 132, false, 9, 8, &mut many), OK);
        assert!(one == many);
        assert!(one.chunks(16).all(|b| b != [0; 16]));
    }

    #[test]
    fn dimensions_non_multiples_de_4() {
        for (w, h) in [(5, 7), (4, 1023), (1, 1), (33, 4)] {
            let mut out = output(w, h, 3);
            assert_eq!(encode(&pattern(w, h), w, h, true, 3, 4, &mut out), OK, "{w}x{h}");
            assert!(out.chunks(16).all(|b| b != [0; 16]), "{w}x{h}");
        }
    }

    #[test]
    fn refuse_les_tailles_incoherentes() {
        let src = pattern(8, 8);
        let mut out = output(8, 8, 1);
        assert_eq!(encode(&src, 8, 9, false, 1, 1, &mut out), ERR_INPUT_SIZE);
        assert_eq!(encode(&src, 8, 8, false, 2, 1, &mut out), ERR_OUTPUT_SIZE);
        assert_eq!(encode(&src, 0, 8, false, 1, 1, &mut out), ERR_ARGUMENT);
        assert_eq!(encode(&src, 8, 8, false, 0, 1, &mut out), ERR_ARGUMENT);
        assert_eq!(encode(&src, 70000, 8, false, 1, 1, &mut out), ERR_ARGUMENT);
    }

    #[test]
    fn la_moyenne_des_mips_est_arrondie() {
        let src = Mip { width: 2, height: 2, pixels: Cow::Owned([[0u8; 4], [1; 4], [1; 4], [0; 4]].concat()) };
        assert_eq!(&*half(&src).pixels, &[1, 1, 1, 1]);
    }
}
