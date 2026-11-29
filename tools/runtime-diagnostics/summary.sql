WITH ordered AS (
  SELECT name, dur / 1000000.0 AS ms,
         ROW_NUMBER() OVER (PARTITION BY name ORDER BY dur) AS rank,
         COUNT(*) OVER (PARTITION BY name) AS samples
  FROM slice
  WHERE name GLOB 'LavPulse.*' AND dur >= 0
)
SELECT name, MAX(samples) AS count, AVG(ms) AS mean_ms,
       MAX(CASE WHEN rank = (samples * 50 + 99) / 100 THEN ms END) AS p50_ms,
       MAX(CASE WHEN rank = (samples * 95 + 99) / 100 THEN ms END) AS p95_ms,
       MAX(CASE WHEN rank = (samples * 99 + 99) / 100 THEN ms END) AS p99_ms,
       MAX(CASE WHEN rank = (samples * 999 + 999) / 1000 THEN ms END) AS p99_9_ms,
       MAX(ms) AS max_ms
FROM ordered
GROUP BY name
ORDER BY name;
