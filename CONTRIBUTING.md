# Как участвовать

Спасибо, что хотите помочь. Проект небольшой, поэтому правила простые.

## Сборка

Нужна только Windows 10/11 и .NET Framework 4.8 (входит в систему).

```powershell
git clone https://github.com/Schwerepanzercompanie/locationwatch.git
cd locationwatch
powershell -File .\build.ps1
```

Скрипт соберёт `LocationWatch.exe`, прогонит сканер в режиме `-scanonly` и положит пакет в `dist/`.
Visual Studio и .NET SDK не требуются — используется `csc.exe` из состава .NET Framework.

Для отладки интерфейса:

```powershell
powershell -STA -File .\LocationWatch.UI.ps1 -autoscan
```

## Стиль кода

- **C# 5** — компилятор `csc.exe` из .NET Framework 4.8 не умеет новее. Без интерполяции строк, `?.`, `nameof`, `async`-лямбд и т.п.
- Только `System.Windows.Forms`, `System.Drawing`, `System.Management`, `System.ServiceProcess`, `System.Web.Extensions` — без NuGet и внешних зависимостей.
- Тексты в интерфейсе — по-русски, комментарии — по-русски.
- Новые проверки добавляйте как `Finding`: `Id`, `Severity`, `Category`, `Title`, `Detail`, `Fix`. Для браузерных пунктов заполняйте `Browser`, `Profile`, `ActionUrl` — по ним работает копирование ссылки.

## Чего не делаем

Это инструмент приватности, поэтому:

- **никакой телеметрии и скрытых сетевых запросов** — только явно включённая проверка внешнего IP;
- не логируем содержимое файлов, буфер обмена и историю браузера;
- не пишем в реестр и не меняем настройки системы — приложение только читает;
- не просим прав администратора без необходимости.

Если предлагаете проверку, которая требует разрешений Windows, опишите это в issue: возможно, она противоречит концепции.

## Тесты

- `LocationWatch.exe -scanonly:out.txt` — прогон сканера без интерфейса, проверяет, что все проверки отрабатывают.
- `powershell -File .\powershell\LocationWatch.ps1 -Mode SelfTest` — самопроверка детекторов на синтетических данных.
- `.\build.ps1` запускает smoke-тест автоматически.

Изменения интерфейса приложите скриншотом.

## Первая публикация

Если репозиторий ещё не создан:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\publish-github.ps1
```

Скрипт поставит `gh` (если нет), попросит войти через браузер, создаст приватный репозиторий `locationwatch`, подставит ссылки в документацию и отправит `main` и тег `v1.1.1`. Тег запускает release-workflow.

## Pull request

1. Ветка от `main`, осмысленное имя (`fix/tabs`, `feat/wifi`).
2. Обновите `CHANGELOG.md` в разделе `Unreleased`.
3. Если меняете поведение — обновите `README.md`.
4. При смене версии поменяйте `AppVersion` в `src/MainForm.cs` (CI сверяет её с тегом).
5. Убедитесь, что `build.ps1` проходит.

Коммиты — короткие, в повелительном наклонении: `fix: не перекрывать прогресс кнопкой`, `feat: закладка справки`.
