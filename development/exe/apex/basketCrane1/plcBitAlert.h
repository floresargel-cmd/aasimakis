#ifndef PLC_BIT_ALERT_H
#define PLC_BIT_ALERT_H

#include <QDialog>
#include <QCloseEvent>
#include <QLabel>
#include <QPushButton>
#include <QTimer>
#include <QVariant>
#include <QVBoxLayout>
#include <functional>

// No nested event loop: PLC polling and the main window keep running.
class PlcBitAlert : public QDialog
{
public:
    explicit PlcBitAlert(const std::function<bool()>& reset, QWidget* parent = 0)
        : QDialog(parent), active(false), clearRequested(false), requestReset(reset)
    {
        setWindowTitle(tr("BC1 \xE2\x80\x93 Load Position Not Cleared"));
        setWindowFlags(Qt::Dialog | Qt::CustomizeWindowHint | Qt::WindowTitleHint);
        setMinimumWidth(420);
        setModal(false);
        QVBoxLayout* layout = new QVBoxLayout(this);
        message = new QLabel(this);
        message->setWordWrap(true);
        layout->addWidget(message);
        resetButton = new QPushButton(tr("Clear Alert"), this);
        layout->addWidget(resetButton);
        confirmationTimer.setSingleShot(true);
        confirmationTimer.setInterval(5000);
        connect(&confirmationTimer, &QTimer::timeout, this, [this]() {
            message->setText(tr("The equipment has not confirmed the reset.\n\nTry Clear Alert again. If the alert remains, contact maintenance."));
            resetButton->setEnabled(true);
        });
        connect(resetButton, &QPushButton::clicked, this, [this]() {
            // A previously reported alert still needs operator acknowledgement,
            // even if the equipment has already cleared the signal itself.
            if (!active) {
                hide();
                return;
            }
            clearRequested = true;
            resetButton->setEnabled(false);
            message->setText(tr("Resetting the alert...\n\nPlease wait for confirmation from the equipment."));
            confirmationTimer.start();
            if (!requestReset()) {
                clearRequested = false;
                confirmationTimer.stop();
                message->setText(tr("The equipment cannot be reached, so the alert could not be reset.\n\nTry again when the connection is restored. If the problem continues, contact maintenance."));
                resetButton->setEnabled(true);
            }
        });
    }

    void observe(const QString& ip, const QString& table, int index, const QVariant& value)
    {
        if (ip != "20.20.20.10" || table != "B3" || index != 0)
            return;
        bool ok = false;
        const int word = value.toInt(&ok);
        if (!ok)
            return;
        const bool nextActive = (static_cast<unsigned int>(word) & (1u << 8)) != 0;
        if (!nextActive) {
            active = false;
            confirmationTimer.stop();
            if (clearRequested) {
                clearRequested = false;
                hide();
            } else if (isVisible()) {
                message->setText(tr("The equipment alert is no longer active.\n\nSelect Clear Alert to acknowledge it and close this message."));
                resetButton->setEnabled(true);
            }
            return;
        }
        if (active)
            return; // Keep the existing dialog for this activation.
        active = true;
        clearRequested = false;
        resetButton->setEnabled(true);
        message->setText(tr("BC1 \xE2\x80\x93 Load Position Not Cleared\n\nSelect Clear Alert to clear the alert and close this message."));
        show();
        raise();
        activateWindow();
    }

    // QDialog routes Escape, accept/reject and done through these methods.
    // Only the Clear Alert handler and its PLC confirmation may hide the dialog.
    void reject() override {}
    void accept() override {}
    void done(int) override {}

protected:
    void closeEvent(QCloseEvent* event) override { event->ignore(); }

private:
    bool active;
    bool clearRequested;
    std::function<bool()> requestReset;
    QLabel* message;
    QPushButton* resetButton;
    QTimer confirmationTimer;
};

#endif
