# In-window menus and overlays / Меню и оверлеи в окне

Context actions share the player overlay. Action menus reuse the card, backdrop and position observers. The queue and library use the row's pointer or touch position. Dropdowns use the native trigger bounds, including display density and scroll. Android ContextClick carries no pointer coordinates, so a mouse context action on a list row uses its center. The feedback wheel keeps the original thumb as its center, with an inward fan near an edge.

Track and artist details open as workspace pages and leave the underlying editor draft in place. Menus opened on a details page appear above the workspace. Back and Escape close the top action before returning to the previous page. Confirmations use explicit actions. Outside taps dismiss anchored menus, search and sort panels, and the feedback wheel. A long-press capture on the thumb survives the opening of the wheel.

Android uses the native workspace container to block descendant focus and accessibility while a modal view owns input. Holding a radial trigger keeps its existing capture. Closing restores the prior input and focus state on the same handler. Windows also restores the keyboard focus of the underlying layer. Media file and folder selection, permissions and OS sharing use the platform UI.

The composition and artist-role selectors in the metadata editor use the same style and input ownership. The shared choice overlay and the compatibility editor dropdown use native CollectionView virtualization above 12 options, including rows with icons. Recycled rows update their text, selection, tint and icon from the current item. Sector outlines are cached per slot by exact geometry and released when a wheel or chart closes.

## Русская версия

Контекстные действия открываются поверх окна LavPulse. Очередь и медиатека используют место касания, выпадающие списки — фактические границы кнопки. Событие Android ContextClick содержит только исходное представление, поэтому меню ПКМ привязывается к центру строки. Круговое меню сохраняет центр на кнопке и раскрывает веер внутрь при нехватке пространства.

Карточки треков и исполнителей открываются в рабочей области и сохраняют черновик редактора. Меню открываются поверх рабочей области. Back и Escape закрывают верхнее действие, затем возвращают к предыдущей странице. Привязанные меню, настройки поиска и сортировки и круговое меню закрываются нажатием снаружи. Подтверждения используют собственные действия.

При открытии прямоугольного оверлея Android ограничивает фокус и доступность на уровне нативного контейнера. Круговое меню оставляет захват жеста исходной кнопке. Обработчики отвязываются от сменившегося нативного представления. Общий оверлей и совместимый список редактора используют виртуализацию CollectionView при числе вариантов больше 12, в том числе для строк со значками. При повторном использовании строки обновляются текст, выделение, цвет и значок. Пути диаграмм переиспользуются при неизменной геометрии и освобождаются при закрытии.

## Device acceptance / Приёмка на устройствах

Open an anchored dropdown with at least 100 options and mixed icons. Scroll in both directions, activate a recycled row by pointer and keyboard, then reopen and dismiss with Back. Repeat in a palette or metadata editor, in a short landscape window, and with large system text. Check the selected value, focus restoration and that dismissal leaves the parent editor open.

Откройте привязанный список из 100 и более вариантов со значками и без них. Прокрутите список в обе стороны, выберите переиспользованную строку указателем и клавиатурой, затем откройте список снова и закройте через Back. Повторите в редакторе палитры или метаданных, в низком альбомном окне и с крупным системным шрифтом. Проверьте выбранное значение, возврат фокуса и сохранение открытого редактора.

## Compatibility overlay lifecycle / Жизненный цикл совместимого оверлея

The compatibility action host attaches when a legacy action opens and detaches on close. Its menu controls are created on the first legacy menu. Reopen a legacy editor or confirmation twice and verify that the old content is released, its focus is restored, and the next opening receives input.

Совместимый хост действий присоединяется при открытии и удаляется из дерева при закрытии. Элементы меню создаются при первом обращении к совместимому меню. Дважды откройте и закройте совместимый редактор или подтверждение. Проверьте отсоединение старого содержимого, возврат фокуса и доступность ввода при повторном открытии.
