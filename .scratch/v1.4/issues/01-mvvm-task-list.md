# 01: MVVM-рендер списка задач

**What to build:** `TaskItem` → ViewModel с `INotifyPropertyChanged` (StatusView, StatusColorView, SizeText, IsChecked, Permanent, IsCustom); список — `ItemsControl` с `DataTemplate` в XAML вместо процедурного `RenderTasks` (~200 строк кода); размеры/статусы/пометки ссылок — привязки вместо `FindSizeTextBlock`/`FindStatusTextBlock`-lookup; контекстное меню Своих путей — в шаблоне. Компоновка строки — визуальный паритет v1.3 (чекбокс, иконка, текст, статус, стрелка, ✕). Обновления из фоновых потоков — через свойства VM на UI-потоке, как сейчас.

**Blocked by:** None.

**Status:** resolved

- [x] `RenderTasks`, `FindSizeTextBlock`, `FindStatusTextBlock`, Tag-lookup удалены — обновления через привязки
- [x] Скриншот до/после: компоновка строки и панели идентична (1200×850)
- [x] Чекбокс/меню/клики строки работают как в v1.3 (выбор, dry-run, «насовсем», открытие пути)
- [x] Статусы из фоновых потоков корректно попадают в строки (анализ, очистка, отмена)
- [x] Сборка без предупреждений; 95 тестов зелёные

## Решения реализации

- TaskItem сам стал VM (без параллельного класса-обёртки): статические поля — разовые привязки, динамические — INPC; окно остаётся тонким рендером, обработчики — code-behind через DataContext (минимальный шаг к MVVM по спеке).
- Урок сессии: капчер окна — PrintWindow(PW_RENDERFULLCONTENT), CopyFromScreen зависит от foreground-lock.
- «История очисток», ShowInfoDialog, OpenExternal — восстановлены при вырезке RenderTasks (сначала потерялись, вернуты дословно).

## Коммиты

- `d51588b` — VM, шаблон, обработчики, скриншот-паритет (95/95)
