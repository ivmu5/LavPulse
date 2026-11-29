# Experimental lossless trace codec

The offline tool handles the float32 matrices and uniformly sampled envelopes of LavPulse diagnostic archives. The application continues to provide CSV for each supported table. Existing replay and training scripts can read the decoded CSV, including the original coordinates and float32 values. The decimal spelling may differ. Source tables can be stored or used in their original ZIPs.

Python uses NumPy from the existing research dependencies. The .NET reader has no package dependencies.

```sh
python tools/rhythm-traces/trace_csv.py pack energy.csv energy.lptr
python tools/rhythm-traces/trace_csv.py unpack energy.lptr energy-restored.csv
dotnet run --project tools/rhythm-traces/LavPulse.TraceCsv.csproj -c Release -- energy.lptr energy-csharp.csv
python -m unittest discover -s tools/rhythm-traces -p "test_*.py"
```

The fixed little-endian header contains `LPTR` (4 bytes), version and layout flags (two uint16, each 1), row and numeric column counts (two uint32), start and stride (two int64), and UTF-8 CSV header length (uint32). The payload contains that UTF-8 header and then four byte planes of column-major float32 samples, least significant byte first. The final 32 bytes are SHA-256 of everything preceding the digest. The outer ZIP can use Deflate. Readers check sizes, version, clock, numeric values and digest, and reject trailing bytes.

The prototype supports at most one million rows, 512 numeric columns and 16 Mi elements. The supported CSV filenames are listed in the Python tool. The codec uses bounded whole-table storage and permits at most 64 MiB of numeric payload per table. Streaming chunk support would require a new layout.

## Экспериментальный кодек численных трасс

Офлайн-конвертер работает с таблицами float32 и регулярными временными координатами из отчётов LavPulse. Python кодирует и декодирует таблицу, C# восстанавливает CSV без дополнительных NuGet-пакетов. Выходные CSV передаются существующим скриптам сравнения и обучения. Порядок полей, время и биты чисел сохраняются. Десятичное представление одного и того же числа может отличаться.

Формат LPTR v1 использует little-endian, неявный шаг, порядок по столбцам и раздельные плоскости четырёх байтов float32. Завершающий SHA-256 проверяет заголовок и данные вместе. Размер, временная шкала и конечность значений проверяются перед записью восстановленного CSV. Внешнее сжатие можно выполнить тем же ZIP Deflate. Экспортёр приложения и исходные архивы используют CSV.

## LPTR v2 blocks

The experimental v2 codec reads CSV in bounded blocks and preserves the declared scalar type. Choose `f64` for double data and `f32` only for a column whose source type is float. Supported integers are signed i32/i64. Booleans are encoded as a byte. An optional integer coordinate is reconstructed from its initial value and step. Irregular coordinates are stored as ordinary columns. File order and signed zero are preserved.

```sh
python tools/rhythm-traces/trace_blocks.py pack metrics.csv metrics.lptr --types i64,f64,f32 --clock 0,0,480
python tools/rhythm-traces/trace_blocks.py unpack metrics.lptr metrics-restored.csv
dotnet run --project tools/rhythm-traces/LavPulse.TraceCsv.csproj -c Release -- metrics.lptr metrics-csharp.csv
```

The little-endian v2 file starts with the eight-byte magic `LPTR 02 00 00 00` and a uint32 JSON schema length. The schema has `names`, `kinds` and `clock`. Each block begins with three uint32 values containing row count, unpacked length and packed length. The next 32 bytes are SHA-256 of those three encoded integers followed by the unpacked bytes. The payload is a ZLIB stream containing column-major byte planes, least significant byte first. A zero block header introduces the footer containing uint64 block count, uint64 total rows and SHA-256 of schema bytes followed by block digests. The reader rejects truncated or trailing file data, invalid dimensions, non-finite scalars and invalid clock ranges. Limits are 4 MiB of uncompressed data per block, 512 columns and 16 GiB of total decoded binary data. Named destinations become visible after complete conversion. The .NET reader still opens v1.

Python `read_blocks` exposes raw typed columns, including zero-copy consumption of decoded columns through `numpy.frombuffer` if NumPy is already in use. Consume the iterator to its end for the footer check. The existing Replay and training jobs can use restored CSV. Producers choose CSV as before. Direct ZIP, training and MAUI integration require validation of the complete archive schema and numerical types.

## Блочный LPTR v2

Кодек обрабатывает таблицу блоками и сохраняет объявленные числовые типы. Поддерживаются float32, float64, int32, int64 и булевы значения. Регулярные целочисленные координаты задаются началом и шагом, нерегулярные хранятся отдельным столбцом. Отрицательный ноль сохраняется. Для данных double выбирайте `f64`. Лимит распакованного блока — 4 МиБ, лимит таблицы — 16 ГиБ численных данных. Проверка включает SHA-256 каждого блока, завершающий хеш, размеры, диапазон часов и полноту файла. При повреждении или прерывании готовый CSV не публикуется. C#-конвертер читает обе версии.

Режим v2 доступен офлайн. Исследовательские скрипты могут читать числовые столбцы из Python `read_blocks` или использовать восстановленный CSV. Для проверки завершающего блока нужно дочитать итератор до конца. Приложение пока экспортирует совместимый ZIP с CSV.
