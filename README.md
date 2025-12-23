# 🔄 PostOra - Oracle to PostgreSQL Migration Tool

<div align="center">

![.NET](https://img.shields.io/badge/.NET-9.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![Oracle](https://img.shields.io/badge/Oracle-F80000?style=for-the-badge&logo=oracle&logoColor=white)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-316192?style=for-the-badge&logo=postgresql&logoColor=white)

**Oracle veritabanından PostgreSQL'e büyük ölçekli veri aktarımı için profesyonel ETL aracı**

</div>

---

## ✨ Özellikler

- 🚀 **Yüksek Performans**: Paralel veri aktarımı ile 2TB+ veri desteği
- 📊 **Gerçek Zamanlı İzleme**: SignalR ile canlı ilerleme takibi
- 🔄 **Otomatik Tip Dönüşümü**: Oracle → PostgreSQL veri tipi eşlemesi
- ⏸️ **Duraklat/Devam Et**: Migrasyon işlemini istediğiniz zaman kontrol edin
- 📋 **Şema Migrasyon**: Tablolar, indeksler, constraint'ler ve sequence'lar
- 🎯 **Seçici Aktarım**: Belirli şema veya tabloları dahil/hariç tutma
- 🔧 **Esnek Ayarlar**: Batch boyutu, paralel worker sayısı ve daha fazlası
- 🌐 **Modern Web UI**: Şık ve kullanımı kolay dashboard

---

## 🏗️ Mimari

```
PostOra/
├── src/
│   ├── PostOra.Api/           # Web API & Frontend
│   │   ├── Controllers/       # REST API endpoints
│   │   └── wwwroot/          # Frontend dashboard
│   ├── PostOra.Core/          # Domain modelleri & arayüzler
│   │   ├── Entities/         # MigrationJob, TableInfo, etc.
│   │   └── Interfaces/       # Service arayüzleri
│   └── PostOra.Infrastructure/ # Servis implementasyonları
│       └── Services/         # Oracle, PostgreSQL, ETL Engine
└── PostOra.sln
```

---

## 🚀 Başlangıç

### Gereksinimler

- .NET 9.0 SDK
- Oracle Database (kaynak)
- PostgreSQL 12+ (hedef)

### 🔌 Offline Kurulum

Bu proje tamamen offline çalışabilir. Tüm bağımlılıklar dahil edilmiştir:

```
PostOra/
├── packages/          # NuGet paketleri (offline)
├── src/PostOra.Api/
│   └── wwwroot/
│       ├── fonts/     # Lokal fontlar
│       └── lib/       # SignalR.js (offline)
└── nuget.config       # Offline paket yapılandırması
```

**Offline mod için:**
1. `nuget.config` dosyasında `nuget.org` kaynağını devre dışı bırakın:
```xml
<disabledPackageSources>
    <add key="nuget.org" value="true" />
</disabledPackageSources>
```

2. Paketleri local klasörden restore edin:
```bash
dotnet restore --packages ./packages
```

### Kurulum

```bash
# Projeyi klonlayın
git clone https://github.com/yourusername/PostOra.git
cd PostOra

# Derleyin
dotnet build

# Çalıştırın
dotnet run --project src/PostOra.Api
```

### Erişim

- 🌐 **Dashboard**: http://localhost:5000
- 📊 **Hangfire Jobs**: http://localhost:5000/hangfire

---

## 📖 Kullanım

### 1. Bağlantı Yapılandırması

**Oracle Connection String:**
```
Data Source=//hostname:1521/service_name;User Id=username;Password=password;
```

**PostgreSQL Connection String:**
```
Host=hostname;Database=dbname;Username=user;Password=password;
```

### 2. Web UI ile Kullanım

1. Dashboard'u açın (http://localhost:5000)
2. **Oracle bağlantısı**: Connection string girin ve "Bağlan" butonuna tıklayın
3. **Şema seçimi**: Bağlantı başarılı olunca şemalar listelenir, birini seçin
4. **Tablo seçimi**: Şema seçilince tablolar listelenir, aktarmak istediğiniz tabloyu seçin
5. **PostgreSQL bağlantısı**: Hedef veritabanı bağlantı bilgilerini girin ve "Bağlan" tıklayın
6. **Ayarlar**: Batch boyutu, "Tablo yoksa oluştur", "Önce temizle" gibi seçenekleri ayarlayın
7. **Aktarım**: "Aktarımı Başlat" butonuna tıklayın ve ilerlemeyi gerçek zamanlı izleyin

### 3. API ile Kullanım

```bash
# Yeni görev oluştur
curl -X POST http://localhost:5000/api/migration \
  -H "Content-Type: application/json" \
  -d '{
    "name": "Production Migration",
    "sourceConnectionString": "Data Source=//oracle:1521/ORCL;User Id=sys;Password=oracle;",
    "targetConnectionString": "Host=postgres;Database=target;Username=postgres;Password=postgres;",
    "settings": {
      "parallelWorkers": 8,
      "batchSize": 50000
    }
  }'

# Analiz başlat
curl -X POST http://localhost:5000/api/migration/{jobId}/analyze

# Migrasyon başlat
curl -X POST http://localhost:5000/api/migration/{jobId}/start

# İlerlemeyi takip et
curl http://localhost:5000/api/migration/{jobId}
```

---

## ⚙️ Ayarlar

| Ayar | Varsayılan | Açıklama |
|------|------------|----------|
| `parallelWorkers` | 4 | Paralel worker sayısı (CPU çekirdeği x 2 önerilir) |
| `batchSize` | 10000 | Her batch'te aktarılacak satır sayısı |
| `migrateSchema` | true | Tablo yapısını (DDL) oluştur |
| `migrateIndexes` | true | İndeksleri oluştur |
| `migrateConstraints` | true | Constraint'leri oluştur |
| `migrateSequences` | true | Sequence'ları oluştur |
| `truncateTargetTables` | false | Hedef tabloları önceden temizle |
| `continueOnError` | true | Hata durumunda devam et |

### Performans Önerileri

**2TB+ veri için önerilen ayarlar:**

```json
{
  "parallelWorkers": 16,
  "batchSize": 50000,
  "migrateIndexes": false  // Veri aktarımından SONRA oluşturun
}
```

**PostgreSQL Optimizasyonları:**
```sql
-- Aktarım öncesi
ALTER SYSTEM SET maintenance_work_mem = '4GB';
ALTER SYSTEM SET max_wal_size = '16GB';
ALTER SYSTEM SET checkpoint_completion_target = 0.9;
SELECT pg_reload_conf();

-- Aktarım sonrası (indeksler için)
REINDEX DATABASE target_database;
VACUUM ANALYZE;
```

---

## 🔄 Veri Tipi Dönüşümü

| Oracle | PostgreSQL |
|--------|------------|
| NUMBER | NUMERIC / INTEGER / BIGINT |
| VARCHAR2 | VARCHAR |
| CHAR | CHAR |
| CLOB | TEXT |
| BLOB | BYTEA |
| DATE | TIMESTAMP |
| TIMESTAMP | TIMESTAMP |
| RAW | BYTEA |
| FLOAT | DOUBLE PRECISION |

---

## 📊 Performans Beklentileri

| Veri Boyutu | Tahmini Süre* | Önerilen Workers |
|-------------|---------------|------------------|
| 10 GB | 30-60 dk | 4 |
| 100 GB | 4-8 saat | 8 |
| 500 GB | 20-40 saat | 16 |
| 1 TB | 40-80 saat | 16 |
| 2 TB | 80-160 saat | 16-32 |

*Network ve disk I/O'ya bağlı olarak değişir

---

## 🛠️ Geliştirme

### Proje Yapısı

- **PostOra.Core**: Domain modelleri ve interface'ler
- **PostOra.Infrastructure**: Veritabanı servisleri ve ETL motoru
- **PostOra.Api**: REST API ve web dashboard

### Build & Test

```bash
# Build
dotnet build

# Run
dotnet run --project src/PostOra.Api

# Watch mode
dotnet watch --project src/PostOra.Api
```

---

## 📝 Lisans

MIT License - Detaylar için [LICENSE](LICENSE) dosyasına bakın.

---

## 🤝 Katkıda Bulunma

1. Fork yapın
2. Feature branch oluşturun (`git checkout -b feature/amazing-feature`)
3. Commit yapın (`git commit -m 'Add amazing feature'`)
4. Push yapın (`git push origin feature/amazing-feature`)
5. Pull Request açın

---

<div align="center">

**PostOra** ile Oracle'dan PostgreSQL'e geçiş hiç bu kadar kolay olmamıştı! 🚀

</div>

