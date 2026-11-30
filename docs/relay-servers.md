# Добавление relay-сервера

Нужен Linux-сервер с публичным IP, SSH-доступом для установки службы, systemd и свободным входящим TCP-портом (по умолчанию 4001). Сборка проекта сейчас подготовлена для Linux x86_64; для ARM64 нужна соответствующая сборка. Дополнительные пакеты на сервер для запуска Go-бинарника не требуются. У провайдера должны быть разрешены этот сервис и необходимый объём трафика.

Процесс `bootstrap-node` выполняет три роли:

- bootstrap: начальная точка подключения к сети;
- DHT: поиск подписанных контактных записей по Peer ID;
- Circuit Relay v2: пересылка зашифрованного трафика между клиентами, когда прямой канал недоступен.

Это не торрент-клиент и не VPN. Relay передаёт данные потоком, не хранит целые пересылаемые файлы. Серверу видны соединения и объём трафика, но содержимое клиентского Noise-канала зашифровано. При успешном LAN/direct файлы не идут через relay, хотя служебное согласование может обращаться к серверу.

## Размещение

Служба: `p2pmessenger-bootstrap.service`; бинарник `/opt/p2pmessenger/bootstrap-node`; конфигурация `/opt/p2pmessenger/config.json`; состояние и постоянный ключ сервера — `/var/lib/p2pm-bootstrap/data`. Исходный unit в `deploy/bootstrap-node.service`. Для нового сервера генерируется собственный ключ. Не копировать клиентские ключи на сервер и не публиковать серверный ключ; публикуется только Peer ID.

Конфигурация `configs/bootstrap.example.json` содержит шаблон. Нужно заменить `announce_addrs` на реальный публичный адрес, убедиться, что порт свободен, установить бинарник/unit, выполнить `systemctl daemon-reload` и `systemctl enable --now p2pmessenger-bootstrap.service`. Не перезапускать VPS и не менять другие службы. При существующем проекте сначала проверить его маркер и сохранить ID.

## Подключение клиентов

Публичный адрес сервера имеет вид `/ip4/IP/tcp/4001/p2p/PEER_ID` (или `/dns4/HOST/tcp/4001/p2p/PEER_ID`).

### macOS: добавить, создать и отправить

Кнопка `Relay` на toolbar открывает список настроенных серверов. Вставьте полный multiaddr и выберите, добавлять ли его также в `bootstrap_nodes`. Команды `relays`, `relay-add` и `relay-remove` работают через локальный IPC, сохраняют остальные поля config.json, проверяют multiaddr и устраняют дубли. Затем нажмите «Перезапустить подключение»: работающий libp2p host не изменяется незаметно. Перед перезапуском дождитесь нужных передач.

«Создать сервер по SSH…» открывает подготовленный `scripts/provision-relay.sh` в Terminal. В GUI указываются IP/DNS, SSH user/port, relay port и необязательный путь к ключу. SSH и sudo пароли вводятся только в Terminal; Fuse их не читает и не сохраняет. При первом подключении пользователь должен проверить fingerprint. Сценарий требует Linux x86_64/systemd, отказывается перезаписывать существующие `/opt/p2pmessenger` и unit, устанавливает новый узел и копирует публичный multiaddr в буфер обмена macOS. Firewall/cloud-порт не изменяется; его нужно открыть отдельно. Реальное развёртывание требует приёмки на выбранном VPS.

В чате кнопка `Relay` рядом с «Файл» открывает выбор одного или нескольких сохранённых адресов; «Отправить все» создаёт обычное сообщение `Fuse relay v1` с выбранными публичными адресами. SSH-пароли, приватные ключи и содержимое config.json туда не входят. macOS-получатель видит карточку и добавляет адреса явной кнопкой; автоматического применения нет. Более старые клиенты видят совместимый обычный текст.

Добавить его в массив `relay_nodes` конфигурации каждого клиента. Если сервер также используется для начального поиска пользователей, добавить в `bootstrap_nodes`. Можно указать несколько серверов. Не заменять весь клиентский config.json фрагментом с двумя массивами: остальные поля должны сохраниться. SSH-данные клиенту не нужны.

Уже установленные приложения читают собственный config.json и не подтягивают изменения из исходников. После сохранения конфигурации перезапустить сетевой процесс; сначала дождаться завершения нужных передач. Профиль и identity.key не удалять. Windows по умолчанию использует `%LOCALAPPDATA%\P2PMessenger\config.json`; расположение Mac-профиля определяется его оболочкой. Android хранит профиль в закрытом каталоге приложения — миграцию серверов следует делать через обновление приложения/специальный импорт, не через удаление приложения.

`internal/config/default-network.json` задаёт встроенные серверы для новых профилей в будущих сборках. Изменение этого файла не меняет настройки уже запущенных клиентов.

<a id="windows"></a>
## Windows: существующий relay и собственная нода

В Windows пункт **шестерёнка → Настройки relay…** открывает сохранённые адреса. Добавление/удаление может одновременно менять bootstrap; остальные настройки профиля сохраняются. После изменения нажмите «Перезапустить сеть». Это перезапускает только ядро, запущенное текущим Fuse; отдельно запущенный процесс требуется перезапустить самостоятельно. «Поделиться relay…» в чате даёт выбрать несколько адресов. Формат совместим с Mac: `Fuse relay v1`, по одному multiaddr на строку. Нажатие «Добавить relay…» у такого сообщения открывает подтверждение, автоматического импорта нет.

Для создания своей ноды выбран административный сценарий через PowerShell/OpenSSH на **новом Linux x86_64/systemd-сервере**. Кнопка в приложении показывает эту инструкцию; GUI не хранит SSH-реквизиты. `scripts/provision-relay.sh` — интерактивный macOS-сценарий, его не нужно запускать на самом сервере.

Соберите серверный бинарник из корня клона:

```powershell
. ./scripts/go-env.ps1
$previousTargetOS = $env:GOOS
$previousTargetArch = $env:GOARCH
try {
    $env:GOOS = 'linux'
    $env:GOARCH = 'amd64'
    New-Item -ItemType Directory -Force .local | Out-Null
    go build -trimpath -o .local/bootstrap-node-linux-amd64 ./cmd/bootstrap
    if ($LASTEXITCODE) { throw 'Relay build failed' }
} finally {
    $env:GOOS = $previousTargetOS
    $env:GOARCH = $previousTargetArch
}
```

Дальше действия выполняются администратором явно. В примерах замените `admin@relay.example` на свой SSH-адрес; fingerprint проверяется перед первым подключением, пароль вводится только в терминале.

```powershell
scp .local/bootstrap-node-linux-amd64 deploy/bootstrap-node.service configs/bootstrap.example.json admin@relay.example:~/
ssh admin@relay.example
```

На новом сервере проверьте архитектуру, systemd и отсутствие прежней установки. При существующем `/opt/p2pmessenger` или unit остановитесь и подготовьте отдельный план обновления с сохранением Peer ID. Для чистого сервера:

```sh
test "$(uname -m)" = x86_64 || exit 1
command -v systemctl || exit 1
test ! -e /opt/p2pmessenger || exit 1
test ! -e /etc/systemd/system/p2pmessenger-bootstrap.service || exit 1
sudo install -d /opt/p2pmessenger
sudo install -m 0755 ~/bootstrap-node-linux-amd64 /opt/p2pmessenger/bootstrap-node
sudo install -m 0644 ~/bootstrap.example.json /opt/p2pmessenger/config.json
sudoedit /opt/p2pmessenger/config.json
```

В редакторе замените пример `announce_addrs` своим публичным адресом и проверьте `listen_addrs`/свободный порт. Только после сохранения правильной конфигурации:

```sh
sudo install -m 0644 ~/bootstrap-node.service /etc/systemd/system/p2pmessenger-bootstrap.service
sudo systemctl daemon-reload
sudo systemctl enable --now p2pmessenger-bootstrap.service
sudo systemctl is-active p2pmessenger-bootstrap.service
sudo journalctl -u p2pmessenger-bootstrap.service -n 40 --no-pager
```

Возьмите публичный `peer_id` из журнала и добавьте multiaddr в Fuse. Входящий relay-порт в облаке/firewall администратор разрешает отдельно. Сохраните серверный каталог состояния, не копируйте приватный ключ в клиент. Этот Windows-сценарий документирован, **на реальном VPS не выполнялся**; приёмка остаётся в TASK-RELAY-003.

## Настройка публичной сборки

В репозитории `internal/config/default-network.json` содержит пустые массивы. Общедоступные серверы проекта не предоставляются. Для собственной сборки укажите свои `bootstrap_nodes` и `relay_nodes` перед компиляцией; Android также упаковывает этот файл в assets. На Windows можно настроить эти массивы в `config.json` профиля после `init`.

Административные скрипты `deploy_initial.py` и `sync_default_network.py` сохраняют найденный адрес в `.local/default-network.json`, не изменяя исходники. Реквизиты для них задаются локально в `.env_server`: поля `ip`, `user`, `pass`. Эти файлы не входят в Git и архив исходников.

Для проверки собственного узла задайте `P2PM_RELAY_TEST_CONFIG` — абсолютный путь к локальному JSON с массивами `bootstrap_nodes` и `relay_nodes` (ровно один relay). Затем выполните `scripts/test-node.ps1 -Run '^TestDeployedRelay$' -Timeout 5m`. Тест создаёт временные профили и проверяет поиск, текст и файл 32 МиБ с SHA-256.
