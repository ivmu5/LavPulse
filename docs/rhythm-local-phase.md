# Local phase replay / Локальная фаза в диагностике

Run the portable checks with a detailed LavPulse report containing audit flux in CSV or LPTR form.

    dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release -- --rhythm-report-phase report.zip

The experiment adds `joint-local-phase` next to the original joint path. The benchmark uses fixed observation windows and the same predictions for each tolerance. The optional experiment is part of the diagnostic executable.

For each beat the decoder considers displacements from −80 to +80 ms in 10 ms steps. It smooths locally normalized broadband flux with a Gaussian. A quadratic anchor penalizes absolute displacement. An absolute difference penalty penalizes adjacent changes in displacement. Bounding each displacement by a third of the smaller adjacent interval preserves order even when the base path has very short intervals. Decoding keeps the sample remainder from the base grid.

The score is a first-order chain. Two passes over ordered states compute the maximum transition score with an absolute difference penalty. For B beats and K=17 states, the decoder takes O(BK) time and BK bytes of predecessor storage. Signal preparation is linear in the trace length. A missing or truncated audit trace skips this comparison.

На 71 отложенной записи RWC локальная коррекция `joint` изменила F1@30 мс с 0,525 до 0,544 и F1@70 мс с 0,621 до 0,624. CMLc снизился с 0,366 до 0,365. Для оценки результата также сверяйте непрерывность, метрический уровень и количество долей.

Команда принимает подробный диагностический ZIP LavPulse. Выводит `joint-local-phase` рядом с `joint` на фиксированных окнах пользовательской разметки. Для запуска нужна полная трасса `audit-flux`.
