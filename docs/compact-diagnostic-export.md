# Compact diagnostic export

The Reports panel offers an optional compact LPTR mode. It produces a schema-4 ZIP. When the audit-flux table has at least 512 bounded rows on its uniform 480-frame clock, its five finite float32 columns are written directly to LPTR v2 with a logical tables manifest. The LPTR entry is stored in ZIP without applying Deflate again. The archive retains CSV for other tables and for an audit table that cannot use this layout. Audio is an independent option. Compatible schema-3 CSV remains the default.

C# Replay reads the typed rows after validating the manifest. Python training resolves either representation and obtains its columns as NumPy arrays. The C# converter still restores old LPTR v1 and LPTR v2 to standalone CSV.

## Компактный отчёт

В настройках отчётов доступна необязательная галочка LPTR. Совместимый ZIP с CSV выбран по умолчанию. В компактном архиве регулярная таблица `audit-flux` может храниться в LPTR v2 рядом с манифестом `tables.json`. Часы и исходные float32 восстанавливаются точно. Остальные таблицы сохраняются в CSV, включая double. Аннотации и текстовые отчёты не меняют представление. Аудио включается отдельной галочкой.

C# Replay и обучающий Python-инструмент принимают оба варианта. Сохранение готового ZIP остаётся атомарным на стороне файлового экспортёра архива.
