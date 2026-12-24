<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/logo-dark.svg">
  <img src="assets/logo-light.svg" alt="MySQL Prompt Assistant" width="640">
</picture>

Tulis permintaan dengan bahasa sehari-hari di dalam klien `mysql`, dan SQL-nya akan diketikkan di baris `mysql>` untuk Anda periksa. Yang menekan Enter tetap Anda sendiri.

<img src="assets/demo.svg" alt="Rekaman terminal: Ctrl+G membuka asisten di dalam klien mysql, permintaan &quot;3 produk termahal yang stoknya di bawah 20&quot; menjadi SELECT di baris mysql, lalu pengguna menekan Enter untuk menjalankannya." width="780">

Rekaman ini berasal dari sesi sungguhan dengan klien `mysql` 8.4.13 dan mode `nlp`, tanpa internet. [Read this page in English.](README.en.md)

## `~>` ini apa?

MySQL Prompt Assistant menjalankan klien `mysql` yang sudah terpasang di komputer Anda, lalu menunggu **Ctrl+G**. Sebelum tombol itu ditekan, yang tampil hanya `mysql` biasa dengan warna, prompt, dan riwayat perintah yang sama. Kesamaan ini diperiksa oleh salah satu tes, yang membandingkan keluaran di layar byte demi byte dengan klien yang dijalankan langsung, kecuali angka yang selalu berubah seperti lama query dan nomor koneksi. Di Windows, yang dibandingkan adalah teks, warna, dan letak kursor di layar.

Setelah Ctrl+G ditekan, baris `nlp ~>` terbuka di bawah prompt. Anda menulis permintaan dalam bahasa Indonesia atau Inggris, kemudian asisten mengetikkan satu `SELECT` di baris `mysql>` **tanpa menekan Enter**. SQL itu masih dapat Anda ubah, dan baru berjalan ketika Anda menekan Enter.

Asisten hanya dapat menulis `SELECT`, sehingga permintaan seperti `hapus produk yang stoknya 0` akan ditolak.

## `~>` cara memasang

### Linux

Anda memerlukan Debian 12 atau yang lebih baru (x64) dan klien `mysql`. Jika memakai ZIP portabel, Anda tidak perlu memasang .NET karena sudah ada di dalamnya.

Unduh `MySQLPromptAssistant-Linux-Debian-portable.zip` dari halaman [Releases](https://github.com/Albatany/sql-helper/releases), lalu:

```bash
unzip MySQLPromptAssistant-Linux-Debian-portable.zip
cd mysql-prompt-assistant
./mysql-assistant launch --db-user NAMA_USER --db-name NAMA_DATABASE
```

Program ini juga dapat dibangun dari kode sumber, dengan SDK .NET 10, `gcc`, dan `make`:

```bash
git clone https://github.com/Albatany/sql-helper.git
cd sql-helper/MySQLPromptAssistant-Linux
./scripts/build-linux.sh
./artifacts/publish/mysql-assistant launch --db-user NAMA_USER --db-name NAMA_DATABASE
```

Server yang dituju adalah `127.0.0.1` port 3306. Untuk server lain, tambahkan `--db-host` dan `--db-port`. Syarat lengkapnya ada di [panduan pemasangan](MySQLPromptAssistant-Linux/docs/INSTALL_LINUX.md).

### Windows

Anda memerlukan Windows 11 (x64) dan `mysql.exe`, yang ikut terpasang bersama MySQL Server. ZIP portabelnya sudah berisi .NET, dan hak administrator tidak diperlukan.

Unduh `MySQLPromptAssistant-Windows-portable.zip` dari halaman [Releases](https://github.com/Albatany/sql-helper/releases), lalu buka PowerShell di folder unduhannya:

```powershell
Expand-Archive MySQLPromptAssistant-Windows-portable.zip .
cd mysql-prompt-assistant
.\MySQLPromptAssistant.exe launch --db-user NAMA_USER --db-name NAMA_DATABASE
```

Untuk membangunnya dari kode sumber, yang diperlukan hanya SDK .NET 10:

```powershell
git clone https://github.com/Albatany/sql-helper.git
cd sql-helper\MySQLPromptAssistant-Windows
.\scripts\build-windows.ps1
.\artifacts\publish\MySQLPromptAssistant.exe launch --db-user NAMA_USER --db-name NAMA_DATABASE
```

Program ini tidak bertanda tangan digital, sehingga Windows dapat menampilkan peringatan. Cara memeriksa berkasnya dan syarat lengkapnya ada di [panduan pemasangan untuk Windows](MySQLPromptAssistant-Windows/docs/INSTALL_WINDOWS.md).

## `~>` cara memakai

1. Jalankan `mysql-assistant launch` seperti di atas. Kata sandi database akan diminta dua kali, yaitu oleh asisten untuk membaca struktur tabel, kemudian oleh `mysql` sendiri.
2. Di prompt `mysql>` yang masih kosong, tekan **Ctrl+G**.
3. Tulis permintaannya, lalu tekan Enter. SQL-nya muncul di baris `mysql>`.
4. Baca SQL itu, dan jika sudah sesuai tekan Enter sekali lagi untuk menjalankannya.

Permintaan berikutnya boleh menyambung yang sebelumnya. Setelah `3 produk termahal`, misalnya, Anda dapat menulis `yang stoknya di bawah 20` atau `only the name and price`.

| Tombol | Ditekan di | Yang terjadi |
|---|---|---|
| Ctrl+G | prompt `mysql>` yang kosong | asisten terbuka |
| Enter | baris `~>` | permintaan dibaca dan SQL-nya diketikkan |
| Enter | baris `mysql>` | SQL dijalankan oleh `mysql` |
| Ctrl+C | baris `mysql>` | SQL yang belum dijalankan dibuang |
| Esc | baris `~>` | asisten ditutup |

Enter yang tertekan dua kali tidak akan menjalankan SQL, karena tombol itu diabaikan selama 0,3 detik setelah SQL muncul, atau 1 detik jika jawabannya datang dari model AI.

### Yang berbeda di Windows

- Programnya bernama `MySQLPromptAssistant.exe`, dan asistennya terbuka di layar tersendiri. Setelah asisten ditutup, layar `mysql` kembali persis seperti sebelumnya.
- Jika di bawah SQL ada baris `Catatan:`, asisten menunggu satu Enter lagi sebelum mengetikkan SQL itu, supaya catatannya sempat Anda baca.
- SQL yang belum dijalankan dibuang dengan Esc.
- Terminal VS Code memakai Ctrl+G untuk keperluannya sendiri, jadi di sana tekan Ctrl+Alt+G.

## `~>` semua perintah

Semua perintah diketik di baris `~>`, sehingga tidak pernah sampai ke `mysql`.

| Perintah | Kegunaan |
|---|---|
| `:mode` | menampilkan semua mode dan mode yang sedang dipakai |
| `:mode NAMA` | pindah ke mode `nlp`, `openai`, `gemini`, `claude`, `custom`, atau `ollama` |
| `:mode NAMA MODEL` | pindah mode dan memilih modelnya, misalnya `:mode ollama llama3.2` |
| `:model` | menampilkan model yang dipakai dan model lain yang tersedia |
| `:model NAMA` | mengganti model di mode yang sama |
| `:schema` | menampilkan tabel dan kolom yang dibaca asisten |
| `:schema refresh` | membaca ulang struktur tabel, misalnya setelah `ALTER TABLE` |
| `:schema DATABASE` | memakai struktur database lain, tanpa mengganti database di `mysql` |
| `:explain` | menjelaskan SQL terakhir dengan kalimat |
| `:history` | menampilkan SQL di sesi ini, paling banyak 20 |
| `:undo` | kembali ke SQL sebelumnya |
| `:reset` | melupakan semua SQL di sesi ini untuk mulai dari awal |
| `:error` | menjelaskan galat terakhir dari `mysql` |
| `:help` | menampilkan daftar perintah |
| `:quit-assistant` | menutup asisten, sama dengan Esc |

Mode awal dapat dipilih saat program dijalankan, misalnya `--mode ollama`. Jika Ctrl+G sudah dipakai oleh terminal atau `tmux`, ganti tombolnya dengan `--shortcut ctrl-t`. Opsi lain dan berkas konfigurasi dijelaskan di [panduan pengguna](MySQLPromptAssistant-Linux/docs/USER_GUIDE.md), dan versi Windows memiliki [panduannya sendiri](MySQLPromptAssistant-Windows/docs/USER_GUIDE.md).

## `~>` pilih mode

| Mode | Yang menulis SQL | Yang dibutuhkan |
|---|---|---|
| `nlp` (bawaan) | tata bahasa di dalam program, sehingga kalimat yang sama selalu menghasilkan SQL yang sama | tidak ada |
| `openai`, `gemini`, `claude` | model AI milik penyedia itu | API key dan internet |
| `custom` | layanan lain yang memakai format OpenAI, misalnya OpenRouter | alamatnya di `config.json`, dan key jika diminta |
| `ollama` | model AI di komputer Anda | [Ollama](https://ollama.com/download) dan satu model |

### Dengan API key

Isi variabel di bawah ini sebelum menjalankan program. Jika variabelnya kosong, key akan ditanyakan saat mode itu dipilih, dan ketikan Anda ditampilkan sebagai bintang. Key hanya disimpan di memori, sehingga hilang ketika program ditutup.

| Mode | Variabel | Model bawaan |
|---|---|---|
| `openai` | `OPENAI_API_KEY` | `gpt-6.3-astra` |
| `gemini` | `GEMINI_API_KEY` | `gemini-flash-latest` |
| `claude` | `ANTHROPIC_API_KEY` | `claude-opus-5-6` |
| `custom` | `MPA_API_KEY` | dipilih sendiri |

Di Windows, variabel itu sebaiknya dibiarkan kosong dan key-nya diketik saat ditanyakan, karena laporan yang dibuat Windows ketika suatu program mogok dapat memuat isi variabel.

Pemakaian API ditagih oleh penyedianya. Struktur database dikirim utuh pada setiap permintaan, jadi database dengan ratusan tabel akan lebih mahal.

### Dengan Ollama

Pasang Ollama, unduh satu model, lalu ketik `:mode ollama` di baris `~>`.

```bash
ollama pull qwen2.5-coder:3b
```

### Pemeriksaan SQL dari model AI

SQL dari model AI baru diketikkan setelah lolos pemeriksaan: isinya harus satu `SELECT`, dengan tabel dan kolom yang memang ada serta fungsi yang terdaftar sebagai aman. Namun, pemeriksaan ini tidak dapat memastikan bahwa model mengerti maksud Anda, jadi bacalah SQL-nya sebelum menekan Enter.

## `~>` contoh permintaan

Contoh ini memakai database berisi tabel `produk`, `pelanggan`, dan `pesanan`. Kedua kalimat di setiap baris menghasilkan SQL yang sama pada mode `nlp`.

| Permintaan | SQL yang diketikkan |
|---|---|
| 3 produk termahal yang stoknya di bawah 20<br>*the 3 most expensive products with stock below 20* | `SELECT * FROM produk WHERE stok < 20 ORDER BY harga DESC LIMIT 3;` |
| berapa jumlah pesanan bulan ini<br>*how many orders this month* | `SELECT COUNT(*) FROM pesanan WHERE tanggal >= '2026-12-01' AND tanggal < '2027-01-01';` |
| total pesanan per bulan<br>*total orders per month* | `SELECT DATE_FORMAT(tanggal, '%Y-%m') AS bulan, SUM(total) FROM pesanan GROUP BY DATE_FORMAT(tanggal, '%Y-%m');` |
| produk yang stoknya di bawah stok minimum<br>*products whose stock is below the minimum stock* | `SELECT * FROM produk WHERE stok < stok_minimum;` |
| produk yang harganya di atas rata-rata<br>*products priced above average* | `SELECT * FROM produk WHERE harga > (SELECT AVG(harga) FROM produk);` |
| kota yang pelanggannya lebih dari 1<br>*cities with more than 1 customer* | `SELECT kota, COUNT(*) FROM pelanggan GROUP BY kota HAVING COUNT(*) > 1;` |
| pelanggan yang belum pernah pesan<br>*customers who never ordered* | `SELECT * FROM pelanggan WHERE NOT EXISTS (SELECT 1 FROM pesanan WHERE pesanan.id_pelanggan = pelanggan.id_pelanggan);` |

Jika suatu kata tidak dikenal atau artinya lebih dari satu, mode `nlp` akan bertanya atau menolak. Kadang di bawah SQL juga ada baris `Catatan:`, yang menjelaskan bagaimana suatu kata dibaca. Misalnya, `total pesanan` dibaca sebagai jumlah semua nilai pada kolom `total`.

## `~>` apa yang keluar dari komputer saya?

| Mode | Yang dikirim | Penerimanya |
|---|---|---|
| `nlp` | tidak ada | tidak ada |
| `ollama` | permintaan, struktur database, dan SQL terakhir | Ollama di komputer Anda |
| `openai`, `gemini`, `claude`, `custom` | permintaan, struktur database, dan SQL terakhir | penyedia yang Anda pilih |

Struktur database berisi nama database, tabel, dan kolom beserta tipe dan relasinya, termasuk pilihan nilai pada kolom `ENUM`. Isi tabel, hasil query, dan kata sandi tidak dikirim oleh asisten. Namun, nilai yang Anda tulis sendiri di dalam permintaan, misalnya nama orang, tentu ikut terkirim.

Model Ollama yang namanya berakhiran `cloud` berjalan di server ollama.com. Jika model seperti itu dipilih, asisten akan menyebutkannya sebelum permintaan pertama dikirim.

## `~>` apa yang belum bisa?

- Versi Windows baru diuji di Windows 11 Pro 26H2 dengan klien dan server MySQL 8.0.46. Klien MariaDB, termasuk yang ada di XAMPP, belum pernah dicoba, begitu pula Windows 10 dan terminal VS Code.
- Di Windows, riwayat perintah `mysql` selalu kosong ketika program baru dijalankan.
- Versi Linux baru diuji di Debian 13 dengan klien dan server MySQL 8.4.13, sedangkan MariaDB yang asli belum pernah dicoba.
- Jawaban sungguhan dari OpenAI, Gemini, Claude, dan Ollama belum pernah diuji, karena pengujian baru memakai server tiruan. Pada tiga layanan pertama, alamat aslinya sudah dihubungi dengan key palsu dan penolakannya terbaca dengan benar.
- Mode `nlp` memakai tata bahasa yang tetap, sehingga sebagian kalimat belum dapat dibaca. Contohnya `pesanan terakhir tiap pelanggan`, `gaji tertinggi kedua`, dan `produk terlaris`.

## `~>` sudah diuji sejauh apa?

Versi Linux lolos 2.032 tes otomatis, dan versi Windows lolos 2.295. Sekitar 1.900 di antaranya sama, karena mesin bahasa dan pemeriksa SQL-nya dipakai bersama. Sebagian menjalankan klien `mysql` yang asli di dalam terminal semu, lalu membaca log server untuk memastikan SQL belum berjalan sebelum Enter ditekan.

Kemampuan mode `nlp` diukur tiga kali dengan kalimat Indonesia dan Inggris yang ditulis sebelum dicobakan ke mesinnya. Yang dicatat hanya percobaan pertama, kemudian kalimat yang gagal dipakai untuk memperbaiki mesin itu.

| Set kalimat | Dimengerti | Ditolak | Salah arti tanpa peringatan |
|---|---|---|---|
| pertama, 61 kalimat | 59 | 1 | 1 |
| kedua, 71 kalimat | 52 | 14 | 5 |
| ketiga, 74 kalimat | 61 | 13 | 0 |

Sebagai pembanding, versi 0.1 hanya mengerti 8 kalimat dari set pertama. Semua kalimat itu disusun oleh pengembangnya sendiri, jadi hasil pada pemakaian nyata dapat berbeda. Selain itu, enam kalimat sempat salah arti tanpa peringatan, sehingga SQL-nya tetap perlu Anda baca sebelum menekan Enter. Rinciannya ada di [laporan pengujian](MySQLPromptAssistant-Linux/docs/TEST_REPORT.md), dan hasil di Windows dicatat di [laporan tersendiri](MySQLPromptAssistant-Windows/docs/TEST_REPORT.md).

## `~>` isi repositori ini

| Berkas | Isi |
|---|---|
| [MySQLPromptAssistant-Linux](MySQLPromptAssistant-Linux) | kode sumber, tes, skrip, dan dokumentasi versi Linux |
| [MySQLPromptAssistant-Windows](MySQLPromptAssistant-Windows) | bagian terminal untuk Windows, dengan tes, skrip, dan dokumentasinya. Mesin bahasanya diambil dari folder Linux |
| [ARCHITECTURE.md](MySQLPromptAssistant-Linux/docs/ARCHITECTURE.md) | rancangan beserta alasan dan pengukuran di baliknya |
| [TROUBLESHOOTING.md](MySQLPromptAssistant-Linux/docs/TROUBLESHOOTING.md) | arti setiap pesan dan cara mengatasinya |

## `~>` boleh saya pakai?

Boleh, dengan [lisensi MIT](LICENSE). Komponen pihak ketiga memakai lisensinya masing-masing, yang dicatat di [THIRD-PARTY-NOTICES.txt](MySQLPromptAssistant-Linux/THIRD-PARTY-NOTICES.txt).

MySQL adalah merek dagang Oracle. Proyek ini tidak berafiliasi dengan Oracle, OpenAI, Google, Anthropic, maupun Ollama.
