# 01: MVVM-рендер списка задач

**What to build:** `TaskItem` → ViewModel с `INotifyPropertyChanged` (StatusView, StatusColorView, SizeText, IsChecked, Permanent, IsCustom); список — `ItemsControl` с `DataTemplate` в XAML вместо процедурного `RenderTasks` (~200 строк кода); размеры/статусы/пометки ссылок — привязки вместо `FindSizeTextBlock`/`FindStatusTextBlock`-lookup; контекстное меню Своих путей — в шаблоне. Компоновка строки — визуальный паритет v1.3 (чекбокс, иконка, текст, статус, стрелка, ✕). Обновления из фоновых потоков — через свойства VM на UI-потоке, как сейчас.

**Blocked by:** None.

**Status:** ready-for-agent

- [ ] `RenderTasks`, `FindSizeTextBlock`, `FindStatusTextBlock`, Tag-lookup удалены — обновления через привязки
- [ ] Скриншот до/после: компоновка строки и панели идентична (1200×850)
- [ ] Чекбокс/меню/клики строки работают как в v1.3 (выбор, dry-run, «насовсем», открытие пути)
- [ ] Статусы из фоновых потоков корректно попадают в строки (анализ, очистка, отмена)
- [ ] Сборка без предупреждений; 95 тестов зелёные
