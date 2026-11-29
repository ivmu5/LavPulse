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
