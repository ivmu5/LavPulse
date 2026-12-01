# In-window menus and overlays / Меню и оверлеи в окне

Context actions share the player overlay. Action menus reuse the card, backdrop and position observers. The queue and library use the row's pointer or touch position. Dropdowns use the native trigger bounds, including display density and scroll. Android ContextClick carries no pointer coordinates, so a mouse context action on a list row uses its center. The feedback wheel keeps the original thumb as its center, with an inward fan near an edge.

A detail opened over the metadata editor leaves the draft in place. A menu called from a detail is placed above that detail. Back and the Windows or Android Escape binding close the top action. Confirmations use explicit actions. Outside taps dismiss anchored menus and the feedback wheel. A long-press capture on the thumb survives the opening of the wheel.

Android uses the native container to block descendant focus and accessibility while a modal view owns input. Holding a radial trigger keeps its existing capture. Closing restores the prior input and focus state on the same handler. Other platforms keep the existing enabled-state guard. Media file and folder selection, permissions and OS sharing use the platform UI.

The composition and artist-role selectors in the metadata editor use the same style and input ownership. Long text-only lists use native CollectionView virtualization. Sector outlines are cached per slot by exact geometry and released when a wheel or chart closes.

## Русская версия

Контекстные действия открываются поверх окна LavPulse. Очередь и медиатека используют место касания, выпадающие списки — фактические границы кнопки. Событие Android ContextClick содержит только исходное представление, поэтому меню ПКМ привязывается к центру строки. Круговое меню сохраняет центр на кнопке и раскрывает веер внутрь при нехватке пространства.

Меню из окна сведений открывается выше него. При открытии сведений поверх редактора черновик сохраняется. Back и Escape в Windows и Android закрывают верхний доступный слой. Закреплённые меню и круговое меню закрываются нажатием снаружи. Подтверждения используют собственные действия.

При открытии прямоугольного оверлея Android ограничивает фокус и доступность на уровне нативного контейнера. Круговое меню оставляет захват жеста исходной кнопке. Обработчики отвязываются от сменившегося нативного представления. Длинные списки текстовых вариантов используют виртуализацию. Пути диаграмм переиспользуются при неизменной геометрии и освобождаются при закрытии.
