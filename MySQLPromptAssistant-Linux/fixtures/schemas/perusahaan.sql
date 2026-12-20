CREATE TABLE bagian (
  kode_bagian INT PRIMARY KEY,
  nama_bagian VARCHAR(100) NOT NULL UNIQUE
);
CREATE TABLE pegawai (
  id_pegawai INT PRIMARY KEY,
  nama_pegawai VARCHAR(120) NOT NULL,
  kode_bagian INT NULL,
  gaji DECIMAL(12,2) NOT NULL,
  kota VARCHAR(60) NULL,
  email VARCHAR(120) NULL,
  tanggal_masuk DATE NULL,
  CONSTRAINT fk_pegawai_bagian FOREIGN KEY (kode_bagian) REFERENCES bagian (kode_bagian)
);
INSERT INTO bagian VALUES (1, 'Keuangan'), (2, 'Produksi'), (3, 'Pemasaran'), (4, 'Riset');
INSERT INTO pegawai VALUES
  (1, 'Budi Santoso', 1, 7500000, 'Jakarta', 'budi@example.test', '2019-03-01'),
  (2, 'Siti Aminah', 2, 4800000, 'Bandung', NULL, '2020-07-15'),
  (3, 'Andi Wijaya', 3, 9200000, 'Jakarta', 'andi@example.test', '2018-01-10'),
  (4, 'Dewi Lestari', 3, 5100000, 'Surabaya', 'dewi@example.test', '2022-11-05'),
  (5, 'Rizky Pratama', NULL, 3900000, NULL, NULL, '2024-02-20');
