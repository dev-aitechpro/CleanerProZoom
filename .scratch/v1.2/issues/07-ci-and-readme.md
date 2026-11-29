# 07: CI (GitHub Actions) + README

**What to build:** Workflow GitHub Actions (windows-latest): на каждый пуш — `dotnet build` + `dotnet test`; на тег `v*` — сборка инсталлятора и портативки скриптами v1.1 с публикацией артефактов. README.md в корне: бренд, описание программы, скриншот главного окна, раздел «Установка» (инсталлятор/портативка), требования, ссылки (Telegram/GitHub), бренд-строка без «Neuralis».

**Blocked by:** None (can start immediately).

**Status:** ready-for-agent

- [ ] `.github/workflows/ci.yml`: build + test на пуш и PR; зелёный прогон на актуальной ветке
- [ ] Отдельная job на тег `v*`: сборка инсталлятора и портативки, артефакты прикрепляются к релизу/журналу
- [ ] README.md: описание, скриншот, установка, требования (Windows 10+, ничего дополнительно), контакты
- [ ] README соответствует бренду (Cleaner Neurocode, издатель без «Neuralis»)
