# Fuse

**Локальный P2P-мессенджер для сообщений и передачи оригинальных файлов.**
Общее Go-ядро, нативные клиенты macOS, Windows и Android. Без центрального аккаунта и облачного хранения истории.

> Сейчас публикуются исходники, а не готовые релизы. Готовых сборок и GitHub Releases пока нет.

## Возможности

- Сообщения и файлы между устройствами по постоянному Peer ID.
- Автоматический маршрут: **LAN → прямое соединение → relay**.
- Передача файлов без перекодирования, с SHA-256 и продолжением после обрыва.
- Несколько файлов и папок, общий прогресс пачки, две исходящие передачи одновременно.
- Автосохранение входящих, миниатюры изображений и первый кадр видео на macOS, действия «Открыть» и Finder.
- Настройка собственных relay и передача их публичных адресов через чат.
- Постоянный профиль: смена названия приложения не создаёт новый ID.

## Статус платформ

| Платформа | Клиент | Состояние |
| --- | --- | --- |
| macOS 14+, Apple Silicon | SwiftUI/AppKit + Go helper | Собирается и проходит локальные проверки; ручная межплатформенная приёмка продолжается |
| Windows x64 | C# WinForms + Go | Исходники и сценарии сборки; текущий GUI требует отдельной проверки |
| Android 8+, ARM64 | Java + общее Go-ядро | Preview; физический LAN-тест остаётся открытым |
| Linux x86_64 | bootstrap/DHT/Circuit Relay v2 | Инфраструктурный узел без пользовательского GUI |

Актуальные ограничения и проверки: [RUNLOG](RUNLOG.md), [CHANGELOG](CHANGELOG.md), [бэклог](docs/backlog.md).

## Быстрый старт на macOS

Нужны macOS 14+, Command Line Tools и Go **1.27.3**.

```sh
git clone https://github.com/Kwentar/fuse.git
cd fuse
git checkout add-macos-client
scripts/setup-go-macos.sh
scripts/build-macos.sh
open "dist/macos-0.4.1-arm64/Fuse.app"
```

`setup-go-macos.sh` скачивает закреплённую версию Go с проверкой SHA-256. Если Go уже установлен:

```sh
GO=/absolute/path/to/go scripts/build-macos.sh
```

При обновлении завершите старый Fuse через **⌘Q** и откройте новый `.app`. Не удаляйте профиль и не создавайте новый ID. Подробности: [сборка macOS](docs/macos-build.md).

## Windows и Android

### Windows

Нужны PowerShell 7, Go 1.27.3 и .NET Framework 4.x:

```powershell
git clone https://github.com/Kwentar/fuse.git
cd fuse
pwsh -File scripts/build-gui.ps1
.\dist\windows-0.4\messenger.exe init
.\dist\windows-0.4\fuse.exe
```

### Android

Нужны JDK 17, Android SDK platform/build-tools 35 и закреплённый Go:

```powershell
pwsh -File scripts/build-android.ps1
```

Результат: `dist/android/fuse-0.4.2-preview-arm64.apk`. Устанавливайте поверх прежней версии, сохраняя подпись и данные.

Платформенные списки работ: [Windows](gui/TODO.md), [Android](android/TODO.md). Полные инструкции: [Windows GUI](docs/gui-files.md), [Android](docs/android.md).

## Настройка сети и relay

Публичный репозиторий **не содержит преднастроенных серверов**. Для новой сети нужны собственные bootstrap/relay-узлы.

На macOS кнопка **Relay** позволяет:

- добавить существующий `/ip4/IP/tcp/4001/p2p/PEER_ID` или DNS-эквивалент;
- использовать его также как bootstrap;
- открыть интерактивную установку нового Linux x86_64-узла по SSH;
- удалить сохранённый адрес и перезапустить подключение.

Рядом с кнопкой «Файл» находится отправка выбранных relay текущему контакту. Передаются только публичные multiaddr — **никогда не SSH-пароли или приватные ключи**. Получатель подтверждает добавление сам.

Инструкции: [relay-серверы](docs/relay-servers.md), [LAN и Android](docs/nearby-transfers.md).

## Безопасность и границы

- TCP, Noise, Yamux и Circuit Relay v2; ключ Peer ID проверяется Noise-каналом.
- Приватный LAN-dial разрешён только для добавленных контактов и локальной подсети.
- Relay видит соединения и объём трафика, но не содержимое Noise-канала.
- Ключ и история **не зашифрованы на диске**; защищайте профиль правами ОС.
- Оба устройства должны быть онлайн. Серверной офлайн-доставки, групп и центральных аккаунтов нет.
- Приложение не меняет firewall, VPN и маршруты ОС. SSH-установка запускается только явно и не меняет firewall VPS.
- Не отправляйте в репозиторий `identity.key`, профили, `.env*`, реальные адреса инфраструктуры, принятые файлы и сборки.

Сообщить об уязвимости: [SECURITY.md](SECURITY.md).

## Проверка исходников

```sh
go test ./... -count=1 -timeout=5m
go vet ./...
scripts/test-macos-ui.sh
scripts/build-macos.sh
```

Дополнительные сетевые сценарии и границы их проверки описаны в [RUNLOG](RUNLOG.md). Успешная сборка не считается приёмкой на физических устройствах.

## Структура

```text
cmd/       входные точки клиента и bootstrap-node
internal/  общее Go-ядро, сеть, хранение, IPC
macos/     SwiftUI/AppKit-клиент и его тесты
gui/       Windows WinForms
android/   Android Java-клиент
docs/      инструкции, исследования и активный бэклог
specs/     протоколы и исторические ТЗ
scripts/   сборка, проверки и администрирование
deploy/    systemd unit для собственного узла
```

## Документы и участие

- [SPEC](SPEC.md) — целевое поведение и совместимость.
- [AGENTS](AGENTS.md) — правила разработки и публикации.
- [REQUESTS](REQUESTS.md) — источники требований.
- [docs/backlog](docs/backlog.md) — единственный активный список задач.
- [CONTRIBUTING](CONTRIBUTING.md) — как предложить изменение.

## Лицензия

Проект распространяется по лицензии [MIT](LICENSE).
