//! Picks a safe address to patch for an inline hook on AArch64.
//!
//! Dobby overwrites the first 12 bytes (adrp/add/br) or 16 bytes (ldr/br/literal) of the hooked function. Unity 6
//! libil2cpp exports many API functions as one-instruction `b` thunks laid out back to back: in the NeonDrop test
//! app (Unity 6000.4.2f1) `il2cpp_runtime_invoke` is `b Runtime::Invoke` and the next three words are the
//! `il2cpp_runtime_class_init`, `il2cpp_runtime_object_init` and `il2cpp_runtime_object_init_exception` thunks.
//! Patching the export therefore corrupts those three functions, and the game crashes the first time Unity calls one
//! of them. `il2cpp_resolve_icall` (hooked by MelonLoader's Il2CppICallInjector) is the same, followed by
//! `il2cpp_alloc` and `il2cpp_free`. A `b` thunk is followed to its target, which is the real function body, and a body that ends inside
//! the patch window is refused instead of being overwritten.
//!
//! The functions here only decode instruction words handed to them, so they are tested on any host.

/// Bytes Dobby may overwrite at the hook address (the 16-byte far form; the near form uses 12).
pub const PATCH_BYTES: usize = 16;
/// Thunks followed before giving up (real libraries use one level; more suggests a loop or data).
const MAX_THUNK_DEPTH: usize = 4;

#[derive(Debug, PartialEq, Eq)]
pub enum TargetError {
    /// Too many chained `b` thunks (or a thunk that branches to itself).
    ThunkLoop(usize),
    /// The function ends (ret/br/b/udf) at this byte offset, inside the patch window.
    TooShort { address: usize, end_offset: usize },
}

impl std::fmt::Display for TargetError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            TargetError::ThunkLoop(a) => write!(f, "branch thunk chain at {a:#x} is too deep or loops"),
            TargetError::TooShort { address, end_offset } => write!(
                f,
                "function at {address:#x} ends after {end_offset} bytes, inside the {PATCH_BYTES}-byte hook patch; \
                 hooking it would overwrite the next function"
            ),
        }
    }
}

/// `b imm26` (unconditional branch, no link).
pub fn is_b(insn: u32) -> bool {
    insn & 0xFC00_0000 == 0x1400_0000
}

/// Target of a `b`/`bl` at `pc`.
pub fn branch_target(pc: usize, insn: u32) -> usize {
    let imm26 = (insn & 0x03FF_FFFF) as i64;
    let offset = ((imm26 << 38) >> 36) as isize; // sign-extend 26 bits, times 4
    (pc as isize).wrapping_add(offset) as usize
}

/// Instructions after which execution never falls through to the next word: `b`, `br`, `ret`, `udf`, `brk`.
pub fn ends_function(insn: u32) -> bool {
    is_b(insn)
        || insn & 0xFFFF_FC1F == 0xD61F_0000 // br xN
        || insn & 0xFFFF_FC1F == 0xD65F_0000 // ret {xN}
        || insn & 0xFFFF_0000 == 0x0000_0000 // udf #imm16
        || insn & 0xFFE0_001F == 0xD420_0000 // brk #imm16
}

/// Resolves `address` to the function body to patch: follows `b` thunks, then checks that the body is at least
/// [`PATCH_BYTES`] long. `read` returns the instruction word at an address.
pub fn resolve(address: usize, read: impl Fn(usize) -> u32) -> Result<usize, TargetError> {
    let mut at = address;
    let mut depth = 0;
    loop {
        let insn = read(at);
        if !is_b(insn) {
            break;
        }
        let next = branch_target(at, insn);
        depth += 1;
        if depth > MAX_THUNK_DEPTH || next == at {
            return Err(TargetError::ThunkLoop(address));
        }
        at = next;
    }

    // The last patched word may itself end the function (a 16-byte function is fine).
    for i in 0..(PATCH_BYTES / 4 - 1) {
        if ends_function(read(at + i * 4)) {
            return Err(TargetError::TooShort { address: at, end_offset: (i + 1) * 4 });
        }
    }
    Ok(at)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::HashMap;

    fn mem(words: &[(usize, u32)]) -> impl Fn(usize) -> u32 {
        let m: HashMap<usize, u32> = words.iter().copied().collect();
        move |a| *m.get(&a).unwrap_or(&0xD503_201F) // nop
    }

    // Words copied from NeonDrop's libil2cpp.so (Unity 6000.4.2f1, arm64-v8a), by file virtual address.
    const NEONDROP: &[(usize, u32)] = &[
        (0x1d3ed58, 0x14013cbf), // il2cpp_runtime_invoke: b 0x1d8e054
        (0x1d3ed5c, 0x140135d1), // il2cpp_runtime_class_init: b 0x1d8c4a0
        (0x1d3ed60, 0x14013e56), // il2cpp_runtime_object_init: b 0x1d8e6b8
        (0x1d3ed64, 0x14013e57), // il2cpp_runtime_object_init_exception: b 0x1d8e6c0
        (0x1d8e054, 0xf81d0ffe), // Runtime::Invoke: str x30, [sp, #-0x30]!
        (0x1d8e058, 0xa90157f6), // stp x22, x21, [sp, #0x10]
        (0x1d8e05c, 0xa9024ff4), // stp x20, x19, [sp, #0x20]
        (0x1d8e060, 0xaa0303f3), // mov x19, x3
        (0x1d3e40c, 0x1400e8cf), // il2cpp_resolve_icall (hooked by Il2CppICallInjector): b 0x1d78748
        (0x1d3e410, 0x14009420), // il2cpp_alloc: b 0x1d63490
        (0x1d3e414, 0x14009425), // il2cpp_free: b 0x1d634a8
        (0x1d78748, 0xd10183ff), // icall resolver body: sub sp, sp, #0x60
        (0x1d7874c, 0xa90457fe), // stp x30, x21, [sp, #0x40]
        (0x1d78750, 0xa9054ff4), // stp x20, x19, [sp, #0x50]
        (0x1d78754, 0xaa0003f3), // mov x19, x0
    ];

    #[test]
    fn neondrop_runtime_invoke_thunk_resolves_to_the_body() {
        assert_eq!(branch_target(0x1d3ed58, 0x14013cbf), 0x1d8e054);
        assert_eq!(resolve(0x1d3ed58, mem(NEONDROP)), Ok(0x1d8e054));
    }

    #[test]
    fn neondrop_resolve_icall_thunk_resolves_to_the_body() {
        // Patching the export itself would overwrite il2cpp_alloc and il2cpp_free.
        assert_eq!(resolve(0x1d3e40c, mem(NEONDROP)), Ok(0x1d78748));
    }

    #[test]
    fn full_function_is_hooked_in_place() {
        assert_eq!(resolve(0x1d8e054, mem(NEONDROP)), Ok(0x1d8e054));
    }

    #[test]
    fn backward_branch_thunk_is_followed() {
        // b -0x100
        let read = mem(&[(0x2000, 0x17FF_FFC0)]);
        assert_eq!(branch_target(0x2000, 0x17FF_FFC0), 0x1F00);
        assert_eq!(resolve(0x2000, read), Ok(0x1F00));
    }

    #[test]
    fn short_function_is_refused() {
        // mov w0, #0 ; ret  -> 8 bytes; a 16-byte patch would clobber the next function
        let read = mem(&[(0x3000, 0x5280_0000), (0x3004, 0xD65F_03C0)]);
        assert_eq!(resolve(0x3000, read), Err(TargetError::TooShort { address: 0x3000, end_offset: 8 }));
    }

    #[test]
    fn function_ending_exactly_at_the_patch_end_is_allowed() {
        // three instructions then ret in the fourth word: 16 bytes
        let read = mem(&[(0x4000, 0xD503_201F), (0x4004, 0xD503_201F), (0x4008, 0xD503_201F), (0x400c, 0xD65F_03C0)]);
        assert_eq!(resolve(0x4000, read), Ok(0x4000));
    }

    #[test]
    fn thunk_to_short_body_is_refused_at_the_body() {
        // b +0x100 -> ret
        let read = mem(&[(0x5000, 0x1400_0040), (0x5100, 0xD65F_03C0)]);
        assert_eq!(resolve(0x5000, read), Err(TargetError::TooShort { address: 0x5100, end_offset: 4 }));
    }

    #[test]
    fn self_branch_and_deep_chains_are_refused() {
        assert_eq!(resolve(0x6000, mem(&[(0x6000, 0x1400_0000)])), Err(TargetError::ThunkLoop(0x6000)));
        let chain: Vec<(usize, u32)> = (0..6).map(|i| (0x7000 + i * 0x10, 0x1400_0004)).collect();
        assert_eq!(resolve(0x7000, mem(&chain)), Err(TargetError::ThunkLoop(0x7000)));
    }

    #[test]
    fn terminators_are_decoded() {
        assert!(ends_function(0xD65F_03C0)); // ret
        assert!(ends_function(0xD61F_0220)); // br x17
        assert!(ends_function(0x1400_0001)); // b
        assert!(ends_function(0x0000_0000)); // udf #0
        assert!(ends_function(0xD420_0000)); // brk #0
        assert!(!ends_function(0x9400_0001)); // bl
        assert!(!ends_function(0xD63F_0220)); // blr x17
        assert!(!ends_function(0x5400_0040)); // b.eq
        assert!(!ends_function(0xB400_0043)); // cbz
    }
}
