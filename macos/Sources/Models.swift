import Foundation

struct Contact: Decodable, Identifiable, Equatable {
    let peerID: String
    let name: String
    var id: String { peerID }
    enum CodingKeys: String, CodingKey { case peerID = "peer_id", name }
}

struct Route: Decodable, Equatable {
    let stage: String
    let route: String
    var label: String {
        switch stage {
        case "trying_lan": return "Проверяем локальную сеть"
        case "negotiating": return "Согласуем соединение"
        case "trying_direct": return "Проверяем прямой канал / NAT"
        case "trying_relay": return "Подключаем relay"
        case "unreachable", "disconnected": return "Нет соединения"
        case "connected": return Self.label(route)
        default: return "Соединение ещё не установлено"
        }
    }
    static func label(_ route: String?) -> String {
        switch route {
        case "lan": return "Локальная сеть"
        case "direct": return "Напрямую"
        case "relay": return "Через relay"
        default: return "Маршрут ещё не выбран"
        }
    }
    var connected: Bool { stage == "connected" && ["lan", "direct", "relay"].contains(route) }
}

struct NodeStatus: Decodable, Equatable {
    let peerID: String
    let state: String
    let bootstrap: String
    let dht: String
    let reservations: Int
    let publication: String
    let lastError: String?
    let connections: Int
    let routes: [String: Route]?
    let config: NodeConfig
    let transfers: TransferCounters?
    enum CodingKeys: String, CodingKey {
        case peerID = "peer_id", lastError = "last_error"
        case state, bootstrap, dht, reservations, publication, connections, routes, config, transfers
    }
}
struct TransferCounters: Decodable, Equatable {
    let uploaded: Int64
    let downloaded: Int64
}
struct NodeConfig: Decodable, Equatable {
    let smartRouting: Bool
    let allowPrivate: Bool
    let relayNodes: [String]?
    let bootstrapNodes: [String]?
    enum CodingKeys: String, CodingKey {
        case smartRouting = "smart_routing", allowPrivate = "allow_private_addresses"
        case relayNodes = "relay_nodes", bootstrapNodes = "bootstrap_nodes"
    }
    func includesInvitation(_ addresses: [String]) -> Bool {
        Set(addresses).isSubset(of: Set(relayNodes ?? []).intersection(bootstrapNodes ?? []))
    }
}
struct RelayAcceptance: Decodable { let active: Bool }
struct RelayEntry: Decodable { let address: String }
struct RelayMutation: Decodable {
    let address: String
    let relays: [String]
    let restartRequired: Bool
    enum CodingKeys: String, CodingKey { case address, relays, restartRequired = "restart_required" }
}
enum RelayShare {
    static let marker = "Fuse relay v1"
    static func message(_ address: String) -> String { message([address]) }
    static func message(_ addresses: [String]) -> String {
        "\(marker)\n\(addresses.joined(separator: "\n"))\nЭто публичные адреса подключения, без SSH-паролей и приватных ключей."
    }
    static func addresses(from text: String) -> [String] {
        let lines = text.split(separator: "\n", omittingEmptySubsequences: false).map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
        guard lines.first == marker else { return [] }
        var seen = Set<String>()
        var addresses = [String]()
        for line in lines.dropFirst() {
            guard line.hasPrefix("/") else { break }
            guard line.contains("/p2p/"), !line.contains(where: { $0.isWhitespace }) else { return [] }
            if seen.insert(line).inserted { addresses.append(line) }
        }
        return addresses
    }
    static func endpoint(_ address: String) -> String {
        let parts = address.split(separator: "/")
        guard parts.count >= 4 else { return "Сервер relay" }
        let host = parts[1].contains(":") ? "[\(parts[1])]" : String(parts[1])
        return "\(host):\(parts[3])"
    }
    static func address(from text: String) -> String? { addresses(from: text).first }
}
struct PeerIdentity: Decodable {
    let peerID: String
    enum CodingKeys: String, CodingKey { case peerID = "peer_id" }
}
struct ChatPayload: Codable, Equatable {
    let text: String
    let timestamp: String
}
struct ChatEvent: Codable, Identifiable, Equatable {
    let messageID: String
    let peerID: String
    let direction: String
    var status: String
    var code: String?
    let route: String?
    let message: ChatPayload
    var id: String { direction + ":" + peerID + ":" + messageID }
    var outgoing: Bool { direction == "out" }
    var retryable: Bool { outgoing && ["not_sent", "delivery_unknown", "rejected"].contains(status) }
    var statusLabel: String {
        switch status {
        case "pending": return "Отправляется"
        case "delivered": return "Доставлено"
        case "stored": return "Получено"
        case "delivery_unknown": return "Исход неизвестен"
        case "not_sent": return "Не отправлено"
        case "rejected": return "Отклонено получателем"
        default: return status
        }
    }
    enum CodingKeys: String, CodingKey {
        case messageID = "message_id", peerID = "peer_id"
        case direction, status, code, route, message
    }
}
struct Delivery: Decodable {
    let messageID: String
    let status: String
    let code: String?
    enum CodingKeys: String, CodingKey { case messageID = "message_id", status, code }
}

struct Transfer: Decodable, Identifiable, Equatable {
    let fileID: String
    let peerID: String
    let name: String
    let size: Int64
    let progress: Int64
    let sha256: String
    let direction: String
    let status: String
    let path: String
    let time: String
    let completedAt: String?
    let hidden: Bool?
    let route: String?
    let error: String?
    let transferred: Int64?
    let bytesPerSecond: Double?
    let exportPath: String?
    let exportError: String?
    var id: String { direction + ":" + peerID + ":" + fileID }
    var outgoing: Bool { direction == "out" }
    var localPath: String? {
        guard finished else { return nil }
        if outgoing { return path.isEmpty ? nil : path }
        if let exportPath, !exportPath.isEmpty { return exportPath }
        return path.isEmpty ? nil : path
    }
    var finished: Bool { status == "delivered" || status == "stored" }
    var terminal: Bool { finished || status == "cancelled" }
    var fraction: Double { size > 0 ? min(1, max(0, Double(progress) / Double(size))) : (finished ? 1 : 0) }
    var active: Bool { outgoing && ["preparing", "connecting", "sending", "reconnecting"].contains(status) }
    var liveProgress: Int64 { max(progress, min(size, transferred ?? progress)) }
    var liveFraction: Double { size > 0 ? min(1, max(0, Double(liveProgress) / Double(size))) : (finished ? 1 : 0) }
    var speed: String { Display.rate(bytesPerSecond ?? 0) }
    var eventTimeLabel: String {
        if status == "cancelled" { return "Отменено" }
        if !finished { return "Добавлено" }
        if completedAt == nil { return "Старая запись · время начала" }
        return outgoing ? "Доставлено" : "Принято"
    }
    var statusLabel: String {
        switch status {
        case "queued", "waiting": return "В очереди"
        case "preparing": return "Подготовка · проверяем SHA-256"
        case "connecting": return "Подключение"
        case "sending": return "Передача"
        case "receiving": return "Приём · ожидаем блоки"
        case "reconnecting": return "Переподключение"
        case "paused": return "Приостановлено"
        case "delivered": return "Доставлено"
        case "stored": return "Получено и проверено"
        case "exporting": return "Сохраняем в папку загрузок"
        case "cancelled": return outgoing ? "Отменено" : "Отменено отправителем"
        case "error", "failed": return "Ошибка"
        default: return status
        }
    }
    enum CodingKeys: String, CodingKey {
        case fileID = "file_id", peerID = "peer_id"
        case name, size, progress, sha256, direction, status, path, time, route, error, transferred
        case completedAt = "completed_at", hidden
        case bytesPerSecond = "bytes_per_second", exportPath = "export_path", exportError = "export_error"
    }
}

struct TransferBatchSummary {
    let count: Int
    let size: Int64
    let progress: Int64
    var fraction: Double { size > 0 ? min(1, max(0, Double(progress) / Double(size))) : 1 }
    init(_ transfers: [Transfer], staged: [StagedFile] = []) {
        count = transfers.count + staged.count
        size = transfers.reduce(0) { $0 + $1.size } + staged.reduce(0) { $0 + $1.size }
        progress = transfers.reduce(0) { $0 + ($1.finished ? $1.size : $1.liveProgress) }
    }
}

enum Display {
    static func latestFirst(_ transfers: [Transfer]) -> [Transfer] {
        transfers.sorted { lhs, rhs in
            let left = lhs.completedAt ?? lhs.time
            let right = rhs.completedAt ?? rhs.time
            if let leftDate = dateValue(left), let rightDate = dateValue(right), leftDate != rightDate {
                return leftDate > rightDate
            }
            return left == right ? lhs.id > rhs.id : left > right
        }
    }
    static func dateValue(_ raw: String) -> Date? {
        let iso = ISO8601DateFormatter()
        iso.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return iso.date(from: raw) ?? ISO8601DateFormatter().date(from: raw)
    }
    static func dateTime(_ raw: String) -> String {
        guard let date = dateValue(raw) else { return "" }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "ru_RU")
        formatter.dateStyle = .medium
        formatter.timeStyle = .short
        return formatter.string(from: date)
    }
    static func rate(_ value: Double) -> String {
        guard value.isFinite, value > 0 else { return "0 КБ/с" }
        return bytes(Int64(min(value, Double(Int64.max / 2)))) + "/с"
    }
    static func bytes(_ value: Int64) -> String {
        ByteCountFormatter.string(fromByteCount: value, countStyle: .binary)
    }
    static func shortID(_ id: String) -> String { id.count > 20 ? String(id.prefix(10)) + "…" + String(id.suffix(8)) : id }
    static func time(_ raw: String) -> String {
        let iso = ISO8601DateFormatter()
        iso.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        let date = iso.date(from: raw) ?? ISO8601DateFormatter().date(from: raw)
        guard let date else { return "" }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "ru_RU")
        formatter.dateFormat = Calendar.current.isDateInToday(date) ? "HH:mm" : "d MMM, HH:mm"
        return formatter.string(from: date)
    }
    static func error(_ raw: String) -> String {
        let messages: [(String, String)] = [
            ("SELF_CONTACT", "Это ваш собственный ID. Укажите ID собеседника."),
            ("INVALID_PEER", "Неверный Peer ID. Скопируйте полный ID собеседника."),
            ("INVALID_NAME", "Введите имя длиной от 1 до 128 байт UTF-8."),
            ("CONTACT_REQUIRED", "Для передачи файлов нужно добавить друг друга в контакты."),
            ("CONTACT_NOT_FOUND", "Собеседник пока не найден. Проверьте ID и подключение."),
            ("RESOURCE_LIMIT", "Ядро занято. Одновременно можно отправлять не более двух файлов."),
            ("FILE_BUSY", "Эта передача уже выполняется."),
            ("FILE_CHANGED", "Исходный файл изменился. Продолжение невозможно; выберите его как новую передачу."),
            ("FILE_ACK_INVALID", "Получено неверное подтверждение. Доставка не подтверждена."),
            ("FILE_NOT_FOUND", "Задача передачи не найдена."),
            ("INVALID_FILE_NAME", "Имя файла содержит недопустимые символы или превышает 255 байт."),
            ("HASH_MISMATCH", "Контрольная сумма не совпала. Файл не принят как готовый."),
            ("INTERRUPTED", "Прервано при завершении приложения. Можно продолжить."),
            ("context canceled", "Передача приостановлена. Подтверждённые данные сохранены."),
            ("NETWORK_RECONNECT", "Восстанавливаем соединение с подтверждённой позиции."),
            ("NETWORK_UNAVAILABLE", "Сеть недоступна. Проверьте соединение и нажмите «Продолжить»."),
            ("IPC_RESULT_UNKNOWN", "Исход операции неизвестен. Проверьте историю; повтор сообщения использует прежний ID."),
            ("NODE_ALREADY_RUNNING", "Профиль уже открыт другим процессом."),
            ("NODE_NOT_RUNNING", "Нет связи с сетевым ядром. Нажмите «Перезапустить подключение»."),
            ("IPC_PATH_TOO_LONG", "Путь профиля слишком длинный для Unix-сокета. Выберите более короткий путь."),
            ("IDENTITY_ERROR", "Не удалось прочитать ключ профиля. ID не изменён. Восстановите профиль из резервной копии."),
            ("PERMISSION_ERROR", "Небезопасные права профиля или нет доступа к файлу."),
            ("unsafe file permissions", "Небезопасные права профиля. Каталог должен иметь права 0700, файлы — 0600."),
            ("STORAGE_ERROR", "Ошибка сохранения. Проверьте свободное место и права доступа."),
            ("no space left", "Недостаточно места на диске. Освободите место и продолжите передачу."),
            ("permission denied", "Нет доступа к файлу или папке. Проверьте разрешения macOS."),
            ("operation not permitted", "macOS запретила доступ. Проверьте разрешения для приложения в Системных настройках."),
            ("no such file", "Файл не найден. Возможно, он был перемещён или удалён."),
            ("ACK_TIMEOUT", "Подтверждение не получено. Сообщение могло быть доставлено; повторите его с прежним ID."),
            ("NO_USABLE_ADDRESS", "Собеседник пока недоступен. Он должен открыть приложение и подключиться к сети.")
        ]
        for (code, message) in messages where raw.localizedCaseInsensitiveContains(code) { return message }
        return raw.isEmpty ? "Операция не завершена." : raw
    }
}
