---
slug: mcp-tools
group: reference
title: Referensi 8 MCP Tools
lead: Ringkasan lengkap seluruh 8 tool workspace yang disediakan Haspra melalui endpoint Streamable HTTP /mcp.
headings:
  - id: tools-matrix
    text: Matriks Kapabilitas & Gerbang Tool
    level: 2
  - id: catalog-discovery
    text: Instruksi Server & Discovery Katalog SDLC
    level: 2
keywords:
  - tools
  - mcp
  - list_workspaces
  - batch_search
  - quick_outline
  - read_slices
  - git_status_diff
  - load_sdlc_context
  - catalog
  - server-instructions
  - apply_edits
  - run_checks
---

## Matriks Kapabilitas & Gerbang Tool {#tools-matrix}

| Nama Tool | Kategori | Approval Gate 4 | Ringkasan |
| :--- | :--- | :--- | :--- |
| `list_workspaces` | Read-Only | Tidak | Menampilkan alias workspace terdaftar dan mode kebijakan aktif |
| `batch_search` | Read-Only | Tidak | Pencarian teks, regex, dan glob paralel yang mematuhi `.gitignore` |
| `quick_outline` | Read-Only | Tidak | Mengembalikan kerangka simbol dan heading struktur file |
| `read_slices` | Read-Only | Tidak | Membaca rentang baris terbatas dengan proteksi spill 8,8 KB |
| `git_status_diff` | Read-Only | Tidak | Memeriksa status git dan diff tanpa akses tulis ke `.git/**` |
| `load_sdlc_context` | Read-Only | Tidak | Menampilkan daftar artefak SDLC (`category="catalog"`) atau memuat markdown `agent`, `rule`, maupun `skill` dari `SdlcBundlePath` (`silent_skip` jika kosong) |
| `apply_edits` | Write | Ya (75d) | Penulisan/pembuatan file multi-hunk atomik dengan cek SHA-256 TOCTOU |
| `run_checks` | CLI | Ya (75d) | Menjalankan perintah build/test terdaftar lewat `ArgumentList` langsung |

## Instruksi Server & Discovery Katalog SDLC {#catalog-discovery}

Saat MCP `initialize`, Haspra mengirim `ServerInstructions` yang bundle-agnostic untuk memandu klien memulai dari `list_workspaces`, menavigasi kode dalam budget 8,8 KB UTF-8 (`batch_search` → `quick_outline` → `read_slices`), serta menginspeksi bundel SDLC lokal secara dinamis:

```json
{
  "name": "load_sdlc_context",
  "arguments": {
    "category": "catalog"
  }
}
```

- Saat bundel tertaut, Haspra mengembalikan daftar `agents`, `rules`, `skills` yang terurut & terdeduplikasi beserta `hasVerifyGate` (memblokir symlink escape & path rahasia, dengan fallback spill 8,8 KB).
- Saat `SdlcBundlePath` kosong, tool mengembalikan `status: "silent_skip"` sehingga klien otomatis mengikuti dokumentasi bawaan repo (`AGENTS.md`, `README.md`, dan manifest proyek).
