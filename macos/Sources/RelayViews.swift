import SwiftUI
import AppKit

struct RelaySettingsView: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    @State private var address = ""
    @State private var bootstrap = true
    @State private var showProvisioning = false

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            HStack {
                Label("Relay-серверы", systemImage: "server.rack").font(.title2.weight(.semibold))
                Spacer()
                Button("Готово") { dismiss() }.keyboardShortcut(.cancelAction)
            }
            Text("Relay помогает соединиться, когда LAN и прямой канал недоступны. Здесь сохраняются только публичные multiaddr, без SSH-паролей и приватных ключей.")
                .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            GroupBox("Добавить существующий relay") {
                VStack(alignment: .leading, spacing: 10) {
                    TextField("/ip4/IP/tcp/4001/p2p/PEER_ID", text: $address)
                        .textFieldStyle(.roundedBorder).font(.system(size: 12, design: .monospaced))
                    Toggle("Также использовать для начального поиска (bootstrap)", isOn: $bootstrap)
                        .font(.caption)
                    HStack {
                        Button("Создать сервер по SSH…") { showProvisioning = true }
                        Spacer()
                        Button("Добавить") {
                            Task {
                                if await model.addRelay(address, bootstrap: bootstrap) { address = "" }
                            }
                        }.buttonStyle(.borderedProminent)
                            .disabled(model.busyRelays || address.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                    }
                }.padding(.vertical, 6)
            }
            if model.relays.isEmpty {
                ContentUnavailableView("Relay не настроены", systemImage: "server.rack", description: Text("Добавьте адрес существующего сервера или создайте свой по SSH."))
                    .frame(minHeight: 130)
            } else {
                List {
                    ForEach(model.relays, id: \.self) { relay in
                        VStack(alignment: .leading, spacing: 9) {
                            Text(relay).font(.system(size: 11, design: .monospaced)).textSelection(.enabled)
                                .fixedSize(horizontal: false, vertical: true)
                            HStack {
                                Button("Отправить в текущий чат") {
                                    Task {
                                        await model.send(RelayShare.message(relay))
                                        model.notice = "Адрес relay отправлен без административных реквизитов"
                                    }
                                }.disabled(model.selectedID == nil || !model.ready)
                                Spacer()
                                Button("Удалить", role: .destructive) {
                                    Task { await model.removeRelay(relay, bootstrap: bootstrap) }
                                }.disabled(model.busyRelays)
                            }.font(.caption)
                        }.padding(.vertical, 5)
                    }
                }.listStyle(.inset).frame(minHeight: 140)
            }
            if model.selectedID == nil {
                Text("Выберите чат, чтобы отправить адрес relay собеседнику. Получатель подтверждает добавление сам.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            HStack {
                if model.busyRelays { ProgressView().controlSize(.small) }
                Text("Изменения применяются после перезапуска сети.").font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("Перезапустить подключение") {
                    Task {
                        await model.reconnect()
                        dismiss()
                    }
                }.disabled(model.starting || !model.initialized)
            }
        }.padding(24).frame(width: 680, height: 650)
            .sheet(isPresented: $showProvisioning) { RelayProvisioningView() }
            .task { await model.loadRelays() }
    }
}

struct RelayProvisioningView: View {
    @Environment(\.dismiss) private var dismiss
    @State private var host = ""
    @State private var user = "root"
    @State private var port = "4001"
    @State private var sshPort = "22"
    @State private var identity = ""
    @State private var error: String?

    private var valid: Bool {
        let hostOK = host.range(of: #"^[A-Za-z0-9._-]+$"#, options: .regularExpression) != nil
        let userOK = user.range(of: #"^[A-Za-z0-9._-]+$"#, options: .regularExpression) != nil
        return hostOK && userOK && (1...65535).contains(Int(port) ?? 0) && (1...65535).contains(Int(sshPort) ?? 0)
    }
    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack {
                Label("Новый relay по SSH", systemImage: "terminal").font(.title2.weight(.semibold))
                Spacer()
                Button("Закрыть") { dismiss() }.keyboardShortcut(.cancelAction)
            }
            Text("Fuse откроет Terminal и установит bootstrap/DHT/Circuit Relay на новый Linux x86_64-сервер с systemd. Существующая установка не перезаписывается. Для sudo могут понадобиться отдельные права.")
                .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Grid(alignment: .leading, horizontalSpacing: 14, verticalSpacing: 12) {
                GridRow { Text("IP или DNS"); TextField("relay.example.com", text: $host).textFieldStyle(.roundedBorder) }
                GridRow { Text("SSH user"); TextField("root", text: $user).textFieldStyle(.roundedBorder) }
                GridRow { Text("SSH port"); TextField("22", text: $sshPort).textFieldStyle(.roundedBorder).frame(width: 110) }
                GridRow { Text("Relay port"); TextField("4001", text: $port).textFieldStyle(.roundedBorder).frame(width: 110) }
                GridRow {
                    Text("SSH-ключ")
                    HStack {
                        TextField("Пусто — пароль в Terminal", text: $identity).textFieldStyle(.roundedBorder)
                        Button("Выбрать…") { chooseKey() }
                    }
                }
            }
            Label("Пароль SSH и пароль sudo вводятся только в Terminal. Fuse их не получает и не сохраняет. При первом подключении проверьте fingerprint сервера.", systemImage: "lock.shield")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Text("После установки публичный multiaddr будет скопирован в буфер обмена. Вернитесь к форме добавления, вставьте его и нажмите «Добавить». TCP-порт relay также должен быть открыт в cloud/firewall; скрипт его не меняет.")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            if let error { Text(error).font(.caption).foregroundStyle(.red) }
            HStack {
                Spacer()
                Button("Открыть Terminal и установить") { launch() }.buttonStyle(.borderedProminent).disabled(!valid)
            }
        }.padding(24).frame(width: 620, height: 510)
    }
    private func chooseKey() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        if panel.runModal() == .OK { identity = panel.url?.path ?? "" }
    }
    private func launch() {
        guard let script = Bundle.main.url(forResource: "provision-relay", withExtension: "sh", subdirectory: "relay-provision") else {
            error = "В приложении не найден сценарий установки relay."
            return
        }
        var args = ["-a", "Terminal", script.path, "--args", "--host", host, "--user", user, "--port", port, "--ssh-port", sshPort]
        if !identity.isEmpty { args += ["--identity-file", NSString(string: identity).expandingTildeInPath] }
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/open")
        process.arguments = args
        do { try process.run(); dismiss() } catch { self.error = error.localizedDescription }
    }
}
