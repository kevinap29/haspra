---
slug: mcp-tools
group: reference
title: Referensi 8 MCP Tools
lead: Ringkasan lengkap seluruh 8 tool workspace yang disediakan Haspra melalui endpoint Streamable HTTP /mcp.
headings:
  - id: tools-matrix
    text: Matriks Kapabilitas & Gerbang Tool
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
| `load_sdlc_context` | Read-Only | Tidak | Memuat konteks aturan & skill Antigravity SDLC lokal |
| `apply_edits` | Write | Ya (75d) | Penulisan/pembuatan file multi-hunk atomik dengan cek SHA-256 TOCTOU |
| `run_checks` | CLI | Ya (75d) | Menjalankan perintah build/test terdaftar lewat `ArgumentList` langsung |
