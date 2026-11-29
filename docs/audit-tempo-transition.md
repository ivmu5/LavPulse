# Diagnostic tempo transitions

Each dynamic programming step selects the best predecessor among 201 BPM states. In log-tempo coordinates, the unclipped transition penalty is proportional to absolute distance. Prefix maxima of the previous scores plus the coordinates and suffix maxima of the previous scores minus the coordinates give the two sides of the distance transform. A global maximum with the capped penalty covers large jumps.

The selected candidates are evaluated with the original double-precision costs. Bounds on the two runner-ups detect an ambiguous decision near floating-point roundoff. That decision uses the full reference search and its existing tie order. Work is linear in the number of BPM states when the bound separates the winner. Worst-case work remains quadratic per window. Backtracking still stores one predecessor per window and state.

The regression check compares paths against the original dense search on random evidence, changing tempos, and exact and near ties.

## Переходы темпа в диагностике

На каждом шаге динамического программирования выбирается предыдущее состояние из 201 значения BPM. В логарифмических координатах штраф до отсечения пропорционален расстоянию между состояниями. Два прохода по сетке находят максимумы слева и справа. Единый глобальный максимум учитывает переходы с отсечённым штрафом.

Кандидаты сравниваются с исходными штрафами двойной точности. Если оценка второго места допускает ничью в пределах ошибки округления, для исходного состояния выполняется полный перебор с прежним порядком разрешения ничьих. При однозначном максимуме число операций на окно линейно по числу значений BPM. В худшем случае сохраняется квадратичная сложность. Для восстановления траектории по-прежнему хранится один предшественник на состояние и окно.

Регрессия сравнивает траектории с полным перебором на случайных признаках, изменениях темпа и почти равных оценках.
