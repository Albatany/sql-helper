# User guide

## The basics

1. Start: `./mysql-assistant launch --db-host 127.0.0.1 --db-user myuser --db-name perusahaan`
2. At an empty `mysql>` prompt press **Ctrl+G**.
3. Write a request and press Enter. You see the SQL over several lines, and then on one line at the `mysql>` prompt.
4. Change it if you like. **Press Enter to run it**, or Ctrl+C to throw it away.

Esc goes back to `mysql` without changing anything. The SQL is inserted on one line because the client treats a line break as Enter.
Enter is ignored for 0.3 seconds after the SQL appears, so a double tap cannot run it.

## What you can ask

Examples use `pegawai (id_pegawai, nama_pegawai, kode_bagian, gaji, kota, email, tanggal_masuk)` and `bagian (kode_bagian, nama_bagian)`.

| Request | SQL |
|---|---|
| tampilkan semua data pegawai | `SELECT * FROM pegawai;` |
| tampilkan nama, gaji, dan kota pegawai | `SELECT nama_pegawai, gaji, kota FROM pegawai;` |
| tampilkan kota unik dari pegawai | `SELECT DISTINCT kota FROM pegawai;` |
| tampilkan pegawai dengan gaji minimal 5 juta | `... WHERE gaji >= 5000000;` |
| ... yang kotanya 'Jakarta' atau 'Bandung' dan gajinya di atas 5 juta | `... WHERE (kota = 'Jakarta' OR kota = 'Bandung') AND gaji > 5000000;` |
| ... yang namanya diawali dengan 'A' | `... WHERE nama_pegawai LIKE 'A%';` |
| ... dengan gaji antara 3 juta dan 5 juta | `... WHERE gaji BETWEEN 3000000 AND 5000000;` |
| ... yang kotanya salah satu dari 'Jakarta', 'Bandung' | `... WHERE kota IN ('Jakarta', 'Bandung');` |
| ... yang kode bagiannya kosong | `... WHERE kode_bagian IS NULL;` |
| hitung jumlah pegawai | `SELECT COUNT(*) FROM pegawai;` |
| tampilkan rata-rata gaji per kota yang rata-rata gajinya di atas 5 juta | `... GROUP BY kota HAVING AVG(gaji) > 5000000;` |
| tampilkan 5 pegawai dengan gaji tertinggi | `... ORDER BY gaji DESC LIMIT 5;` |
| tampilkan nama pegawai beserta nama bagiannya | `... INNER JOIN bagian ON pegawai.kode_bagian = bagian.kode_bagian;` |
| ... termasuk pegawai yang tidak punya bagian | `... LEFT JOIN bagian ON ...;` |
| ... termasuk bagian yang belum punya pegawai | `... RIGHT JOIN bagian ON ...;` |

**Names.** Use spaces instead of underscores, add `-nya`, or use common synonyms (`karyawan`, `upah`, `salary`). If a name exists in
several tables, write it in full: `bagian.kode_bagian`. Names between backticks are taken literally.

**Values.** Put text between quotes: `'Budi Santoso'`. Dates are written `2024-01-31`.

**Numbers.** `5.000.000`, `5 juta`, `2,5 juta`, `1 juta 500 ribu`, `750rb` and `Rp 5.000` all work. Dots in groups of three separate
thousands; any other dot is a decimal point. A comma separates values, except directly before `ribu`, `juta`, `miliar` or `triliun`.

**Joins** are made only from foreign keys declared in the database.

**Notes.** A line starting with `Catatan:` tells you how an unclear word was read, for example `jumlah` as `SUM`. Check it before Enter.

## Continuing a query

`tambahkan kondisi kode bagian lebih dari 2` · `atau gajinya di atas 9 juta` · `tambahkan nama bagian` · `urutkan berdasarkan gaji tertinggi` ·
`batasi 10 data` · `ubah batas menjadi 3` · `hapus pengurutan` · `hapus kondisi kota` · `hapus kolom gaji` · `ganti kondisi menjadi gaji minimal 5 juta` ·
`kembali ke query sebelumnya`

If you edited the inserted SQL by hand, the assistant no longer knows what it says and asks for a new, complete request.

## Commands

| | |
|---|---|
| `:schema` | show tables and columns |
| `:schema refresh` | read the structure again, after `ALTER TABLE` for example |
| `:schema NAME` | use another database's structure. This does not change the database in `mysql`; run `USE name;` there too |
| `:explain` | describe the last query in words |
| `:history`, `:undo`, `:reset` | queries of this session (up to 20, in memory only) |
| `:error` | explain the last error from `mysql` |
| `:help`, `:quit-assistant` | help; back to `mysql` |

## Not supported in this version

`INSERT`, `UPDATE`, `DELETE`, `CREATE`, `ALTER`, `DROP`, `TRUNCATE`, transactions, subqueries, `UNION`, window functions, stored
procedures, self-joins, joins without a foreign key, comparing two columns, and "rows without a match" (`bagian yang tidak punya pegawai`).

## Options

`mysql-assistant launch [options] [-- arguments for mysql]`

| Option | Default |
|---|---|
| `--mysql-path PATH` | `mysql`, then `mariadb`, from `PATH` |
| `--db-host`, `--db-port` | `127.0.0.1`, `3306` |
| `--db-socket PATH` | none; replaces host and port |
| `--db-user`, `--db-name` | your Linux user name; none |
| `--tls-mode MODE` | `Preferred`. Also `Disabled`, `Required`, `VerifyCA`, `VerifyFull`. Used for both connections |
| `--tls-ca PATH` | none |
| `--shortcut KEY` | `ctrl-g` |
| `--prompt-pattern REGEX` | none; for a changed `mysql` prompt, may be repeated |

Everything after `--` goes to the client unchanged and **replaces** the connection arguments the assistant would build, so a login path
or option file works: `mysql-assistant launch --db-user ani --db-name toko -- --login-path=kerja toko`. Passwords on the command line are refused.

## Configuration file

Optional, read-only for the application: `~/.config/mysql-prompt-assistant/config.json` (or under `$XDG_CONFIG_HOME`).

```json
{
  "host": "127.0.0.1",
  "user": "myuser",
  "database": "perusahaan",
  "shortcut": "ctrl-t",
  "promptPatterns": ["\\w+@\\w+> "],
  "synonyms": { "kuli": "pegawai" }
}
```

Other names: `port`, `socket`, `mysqlPath`, `tlsMode`, `tlsCa`. Any unknown name is an error, so a password cannot be stored here by accident.

## Privacy

Passwords are asked for on screen and kept in memory only. Requests, queries and errors are never written to a file by the assistant.
(`mysql` itself keeps its usual history in `~/.mysql_history`.) The only queries the assistant runs are four `SELECT`s on
`INFORMATION_SCHEMA`. It never reads table rows.
