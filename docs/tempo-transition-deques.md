# Legacy tempo transition window

For tempo bin c the predecessor at j contributes score[j] minus k times the absolute distance from c to j within 24 bins. On j ≤ c rank by score[j] + k·j, and on j ≥ c rank by score[j] − k·j. Two monotone queues supply the best local predecessors in linear time. Compare both candidates and the unrestricted jump using the original arithmetic and left-to-right tie rule. The path and backtrack representation are unchanged.

For finite values the ranking error comes from the rounded slope, index multiplication, affine addition, and the original penalty and subtraction. A guard of 2^-48 times the magnitude scale covers these operations. A close transformed comparison sends the entire layer through the unchanged direct scan. Ordinary layers cost O(B) for B tempo bins, guarded layers O(49B), with three extra integer arrays. The portable regression compares the complete path against independent enumeration on 240 matrices including nearly tied and large scores.

## Ограниченное окно переходов темпа

Для линейного штрафа максимум на каждой стороне от текущего индекса сводится к максимуму аффинной функции в скользящем окне. Две монотонные очереди восстанавливают эти индексы, а сами оценки вычисляются в прежнем порядке. При слишком близком сравнении выполняется прежний перебор слоя. Оптимизация относится к штатному пути темпа, где используется линейный штраф в ограниченном окне. Диагностическая траектория со штрафом по логарифмической шкале имеет другой переход.

The A/B/B/A Linux x64 test used 450 windows × 401 bins, with 144 measured paths per variant and input class. Smooth synthetic scores improved from 17.03 to 6.70 ms median. Extremely large, tied scores triggered the direct-scan guard and took 9.16 vs 10.05 ms. The paths matched SHA-256 in each class. Allocation grew by 4,896 bytes per path in this case.
