# Diagnostic CSV formatting

The exporter formats matrix cells directly into the reusable row buffer. Other numeric rows use invariant interpolated string handlers. This removes intermediate cell strings, boxed arguments and argument arrays from the numeric export. CSV fields retain the round-trip formats, order and separators of schema 18. Compression and the archive container are shared with existing readers.

## Форматирование диагностических отчётов

Ячейки матриц форматируются прямо в переиспользуемый буфер строки. Остальные численные строки используют интерполяцию с инвариантной культурой. Это устраняет временные строки отдельных чисел, упаковку значений и массивы аргументов при экспорте. Порядок столбцов, разделители и точность записи чисел соответствуют схеме 18. Архив и режим сжатия совместимы с используемыми парсерами.
