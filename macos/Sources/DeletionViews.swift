import SwiftUI

struct DeleteMessageConfirmation: View {
    @EnvironmentObject var model: AppModel
    let event: ChatEvent
    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            Label("Удалить сообщение?", systemImage: "trash").font(.title2.weight(.semibold))
            Text(event.message.text).lineLimit(4).foregroundStyle(.secondary)
                .frame(maxWidth: .infinity, alignment: .leading)
            Text("Только на этом Mac. У собеседника сообщение останется.")
                .font(.callout).foregroundStyle(.secondary)
            HStack {
                Button("Отмена") { model.deleteMessageTarget = nil }.keyboardShortcut(.cancelAction)
                Spacer()
                Button("Удалить", role: .destructive) {
                    Task {
                        await model.deleteMessage(event)
                        model.deleteMessageTarget = nil
                    }
                }.keyboardShortcut(.defaultAction)
            }
        }.padding(24).frame(width: 420)
    }
}

struct DeleteFileConfirmation: View {
    @EnvironmentObject var model: AppModel
    let transfer: Transfer
    @State private var deleteLocal = true
    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            Label("Удалить файл из чата?", systemImage: "trash").font(.title2.weight(.semibold))
            Text(transfer.name).font(.callout.weight(.medium)).lineLimit(2)
            Toggle("Также удалить локальный файл", isOn: $deleteLocal)
            Text(transfer.outgoing
                ? "Внимание: локальный исходный файл на этом Mac будет удалён. У получателя его копия останется."
                : "Локальная полученная копия будет удалена. У отправителя оригинал останется.")
                .font(.caption).foregroundStyle(.orange).fixedSize(horizontal: false, vertical: true)
            if !transfer.terminal {
                Text("Активная передача будет сначала отменена.").font(.caption).foregroundStyle(.secondary)
            }
            Text("Действие локальное. У собеседника файл и запись останутся.")
                .font(.callout).foregroundStyle(.secondary)
            HStack {
                Button("Отмена") { model.deleteFileTarget = nil }.keyboardShortcut(.cancelAction)
                Spacer()
                Button("Удалить", role: .destructive) {
                    Task {
                        await model.deleteFile(transfer, deleteLocal: deleteLocal)
                        model.deleteFileTarget = nil
                    }
                }.keyboardShortcut(.defaultAction)
            }
        }.padding(24).frame(width: 460)
    }
}
