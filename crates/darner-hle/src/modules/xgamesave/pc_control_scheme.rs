//! Serve the game's Classic layout to GGAA, whose bindings use that layout.

use super::runtime;
use super::super::pc_gameinput;

const TITLE_ID: u32 = 0x7952_987a;
const PROFILE: &str = "SettingsProfileSettings";
const DATA: &str = "Save Game Data";
const HEADER: &str = "Save Game Header";
const ASAV_HEADER: usize = 0x170;
const LAYOUT_PATH: &[&[u8]] = &[
    b"$0x8c1c3948",
    b"$0x23683a0d",
    b"$0xfb387d8b",
    b"$0xa28adf98",
];
const CLASSIC: u8 = b'1';

pub(super) fn for_read(
    container: &str,
    blobs: &mut [(String, Vec<u8>)],
    companion: impl Fn(&str) -> Option<Vec<u8>>,
) {
    if container == PROFILE
        && pc_gameinput::pc_input_profile()
        && runtime::title().id == TITLE_ID
        && rewrite_read(blobs, companion)
    {
        tracing::info!("GGAA PC input: using the Classic controller layout");
    }
}

/// Either blob can be requested on its own. The companion is fetched from
/// the same committed version so each reply describes one valid profile.
fn rewrite_read(
    blobs: &mut [(String, Vec<u8>)],
    companion: impl Fn(&str) -> Option<Vec<u8>>,
) -> bool {
    if !blobs.iter().any(|(name, _)| matches!(name.as_str(), DATA | HEADER)) {
        return false;
    }
    let read = |wanted: &str| {
        blobs.iter().find_map(|(name, bytes)| (name == wanted).then(|| bytes.clone()))
            .or_else(|| companion(wanted))
    };
    let (Some(mut data), Some(mut header)) = (read(DATA), read(HEADER)) else {
        return false;
    };
    if !apply_classic(&mut data, &mut header) {
        return false;
    }
    for (name, bytes) in blobs {
        match name.as_str() {
            DATA => bytes.clone_from(&data),
            HEADER => bytes.clone_from(&header),
            _ => {}
        }
    }
    true
}

fn read_u32(bytes: &[u8], start: usize) -> Option<u32> {
    Some(u32::from_le_bytes(bytes.get(start..start + 4)?.try_into().ok()?))
}

/// Return the string body and what follows it. Keys we look up are ASCII
/// literals, so an escaped key is skipped without decoding it.
fn string(input: &[u8]) -> Option<(&[u8], &[u8])> {
    let text = input.strip_prefix(b"\"")?;
    let mut escaped = false;
    for (index, &byte) in text.iter().enumerate() {
        if escaped {
            escaped = false;
        } else if byte == b'\\' {
            escaped = true;
        } else if byte == b'"' {
            return Some((&text[..index], &text[index + 1..]));
        }
    }
    None
}

/// Skip one field value without reserializing the enclosing JSON.
fn after_value(mut input: &[u8]) -> Option<&[u8]> {
    let mut depth = 0_usize;
    while let Some((&byte, tail)) = input.split_first() {
        match byte {
            b'"' => {
                input = string(input)?.1;
                continue;
            }
            b'[' | b'{' => depth += 1,
            b',' | b'}' | b']' if depth == 0 => return Some(input),
            b'}' | b']' => depth -= 1,
            _ => {}
        }
        input = tail;
    }
    None
}

fn member<'a>(object: &'a [u8], key: &[u8]) -> Option<&'a [u8]> {
    let mut input = object.trim_ascii_start().strip_prefix(b"{")?.trim_ascii_start();
    let mut found = None;
    while !input.starts_with(b"}") {
        let (name, tail) = string(input)?;
        let value = tail.trim_ascii_start().strip_prefix(b":")?.trim_ascii_start();
        let tail = after_value(value)?;
        if name == key {
            let value = value[..value.len() - tail.len()].trim_ascii_end();
            if found.replace(value).is_some() {
                return None;
            }
        }
        if tail.starts_with(b"}") {
            break;
        }
        input = tail.strip_prefix(b",")?.trim_ascii_start();
    }
    found
}

/// Check the observed ASAV v2 profile structure before touching the JSON.
/// The size stays the same, and non-controller preferences keep their bytes.
fn layout_value(bytes: &[u8]) -> Option<usize> {
    if !bytes.starts_with(b"ASAV")
        || read_u32(bytes, 4)? != 2
        || read_u32(bytes, 8)? != 2
        || read_u32(bytes, 12)? != 1
        || read_u32(bytes, 16)? != 0
        || read_u32(bytes, 24)? != 0
        || read_u32(bytes, 28)? as usize != bytes.len()
    {
        return None;
    }
    let start = read_u32(bytes, 20)? as usize;
    if start != ASAV_HEADER {
        return None;
    }
    let json = bytes.get(start..)?;
    let json_text = std::str::from_utf8(json).ok()?.trim();
    if !json_text.starts_with('{') || !json_text.ends_with('}') {
        return None;
    }
    let value = LAYOUT_PATH.iter().try_fold(json, |object, key| member(object, key))?;
    if !matches!(value, [b'0'..=b'2']) {
        return None;
    }
    Some(value.as_ptr().addr() - bytes.as_ptr().addr())
}

/// Signed-byte Jenkins one-at-a-time, as used by the game's save format.
fn joaat(bytes: &[u8], seed: u32) -> u32 {
    let hash = bytes.iter().fold(seed, |hash, &byte| {
        let hash = hash.wrapping_add(i32::from(byte as i8) as u32);
        let hash = hash.wrapping_add(hash << 10);
        hash ^ (hash >> 6)
    });
    let hash = hash.wrapping_add(hash << 3);
    let hash = hash ^ (hash >> 11);
    hash.wrapping_add(hash << 15)
}

fn header_hash(header: &[u8]) -> u32 {
    let hash = joaat(&header[0x10..0x18], 0);
    let hash = joaat(&header[0x24..0x124], hash);
    [0x18, 0x1c, 0x20, 0x08].into_iter()
        .fold(hash, |hash, offset| joaat(&header[offset..offset + 4], hash))
}

fn valid_pair(profile: &[u8], header: &[u8]) -> bool {
    if header.len() != 0x128
        || read_u32(header, 0) != Some(6)
        || read_u32(header, 4) != Some(profile.len() as u32)
        || read_u32(header, 0x18) != Some(0)
        || header[0x10..0x18] != profile[0x20..0x28]
        || header[0x1c..0x24] != profile[0x18..0x20]
        || header[0x24..0x124] != profile[0x28..0x128]
    {
        return false;
    }
    let mut asav: [u8; ASAV_HEADER] = profile[..ASAV_HEADER].try_into().expect("checked layout");
    asav[0x160..0x164].fill(0);
    read_u32(profile, 0x160) == Some(joaat(&asav, 0x4bf6_72ed))
        && read_u32(header, 8) == Some(joaat(profile, 0))
        && read_u32(header, 12) == Some(header_hash(header))
}

fn update_header(profile: &[u8], header: &mut [u8]) {
    let data_hash = joaat(profile, 0);
    header[8..12].copy_from_slice(&data_hash.to_le_bytes());
    let hash = header_hash(header);
    header[12..16].copy_from_slice(&hash.to_le_bytes());
}

fn apply_classic(profile: &mut [u8], header: &mut [u8]) -> bool {
    let Some(offset) = layout_value(profile) else {
        return false;
    };
    if profile[offset] == CLASSIC || !valid_pair(profile, header) {
        return false;
    }
    profile[offset] = CLASSIC;
    update_header(profile, header);
    true
}

#[cfg(test)]
mod tests {
    use super::*;

    fn profile(json: &[u8]) -> Vec<u8> {
        let mut out = vec![0; ASAV_HEADER];
        out[..4].copy_from_slice(b"ASAV");
        for (offset, value) in [(4, 2_u32), (8, 2), (12, 1), (20, 0x170)] {
            out[offset..offset + 4].copy_from_slice(&value.to_le_bytes());
        }
        let length = (out.len() + json.len()) as u32;
        out[28..32].copy_from_slice(&length.to_le_bytes());
        let checksum = joaat(&out, 0x4bf6_72ed);
        out[0x160..0x164].copy_from_slice(&checksum.to_le_bytes());
        out.extend_from_slice(json);
        out
    }

    fn header(profile: &[u8]) -> Vec<u8> {
        let mut out = vec![0; 0x128];
        out[..4].copy_from_slice(&6_u32.to_le_bytes());
        out[4..8].copy_from_slice(&(profile.len() as u32).to_le_bytes());
        out[0x10..0x18].copy_from_slice(&profile[0x20..0x28]);
        out[0x1c..0x24].copy_from_slice(&profile[0x18..0x20]);
        out[0x24..0x124].copy_from_slice(&profile[0x28..0x128]);
        update_header(profile, &mut out);
        out
    }

    const DEFAULT: &[u8] = br#"{"$0xa28adf98":2,"$0x8c1c3948":{"$0x23683a0d":{"$0xfb387d8b":{"skip":["\\\"}",{}],"$0xa28adf98": 0,"another":0}}}}"#;

    #[test]
    fn classic_changes_only_the_layout_digit() {
        let original = profile(DEFAULT);
        let expected = profile(br#"{"$0xa28adf98":2,"$0x8c1c3948":{"$0x23683a0d":{"$0xfb387d8b":{"skip":["\\\"}",{}],"$0xa28adf98": 1,"another":0}}}}"#);
        let mut served = original.clone();
        let mut metadata = header(&original);
        assert!(apply_classic(&mut served, &mut metadata));
        assert_eq!(served, expected);
        assert_eq!(metadata, header(&expected));
        assert!(!apply_classic(&mut served, &mut metadata));
        assert_eq!(original[layout_value(&original).unwrap()], b'0');
    }

    #[test]
    fn classic_leaves_unknown_profile_layouts_untouched() {
        for json in [
            br#"{"$0xa28adf98":0}"#.as_slice(),
            br#"{"$0x8c1c3948":{"$0x23683a0d":{"$0xfb387d8b":{"$0xa28adf98": 10}}}}"#,
            br#"{"$0x8c1c3948":{"$0x23683a0d":{"$0xfb387d8b":{"$0xa28adf98": "0"}}}}"#,
            br#"{"$0x8c1c3948":{"$0x23683a0d":{"$0xfb387d8b":{"$0xa28adf98": 0,"$0xa28adf98": 2}}}}"#,
        ] {
            let original = profile(json);
            let mut served = original.clone();
            assert!(!apply_classic(&mut served, &mut header(&original)));
            assert_eq!(served, original);
        }
        let mut broken = profile(DEFAULT);
        let mut metadata = header(&broken);
        broken[28] ^= 1;
        assert!(!apply_classic(&mut broken, &mut metadata));
    }

    #[test]
    fn related_blobs_are_coherent_for_each_read_shape() {
        let data = profile(DEFAULT);
        let metadata = header(&data);
        let pair = [(DATA.to_owned(), data), (HEADER.to_owned(), metadata)];
        let mut both = pair.clone();
        assert!(rewrite_read(&mut both, |_| panic!("already read both blobs")));
        for (index, (name, bytes)) in pair.iter().enumerate() {
            let mut one = [(name.clone(), bytes.clone())];
            assert!(rewrite_read(&mut one, |key| {
                (pair[1 - index].0 == key).then(|| pair[1 - index].1.clone())
            }));
            assert_eq!(one[0], both[index]);
            let mut missing = [(name.clone(), bytes.clone())];
            assert!(!rewrite_read(&mut missing, |_| None));
            assert_eq!(missing[0], pair[index]);
        }
        let mut invalid = pair;
        invalid[1].1[8] ^= 1;
        let original = invalid.clone();
        assert!(!rewrite_read(&mut invalid, |_| None));
        assert_eq!(invalid, original);
    }
}
