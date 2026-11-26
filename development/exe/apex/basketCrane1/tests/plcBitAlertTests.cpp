#include "../plcBitAlert.h"
#include <QApplication>
#include <QEventLoop>
#include <QKeyEvent>
#include <QtPlugin>
#include <iostream>
#include <cstdlib>

Q_IMPORT_PLUGIN(QWindowsIntegrationPlugin)

static void check(bool condition, const char* description)
{
    if (!condition) {
        std::cerr << "FAIL: " << description << std::endl;
        std::exit(1);
    }
}

int main(int argc, char** argv)
{
    QApplication app(argc, argv);
    int writes = 0;
    bool connected = true;
    PlcBitAlert alert([&]() { ++writes; return connected; });
    const auto report = [&](int word) { alert.observe("20.20.20.10", "B3", 0, word); };
    report(0);
    check(!alert.isVisible(), "zero does not alert");
    alert.observe("20.20.20.40", "B3", 0, 256);
    alert.observe("20.20.20.10", "N20", 0, 256);
    alert.observe("20.20.20.10", "B3", 1, 256);
    alert.observe("20.20.20.10", "B3", 0, "invalid");
    report(255);
    check(!alert.isVisible(), "unrelated tags and other bits do not alert");
    report(256);
    check(alert.isVisible(), "bit 8 at startup opens popup");
    check(alert.findChildren<QPushButton*>().size() == 1, "Clear Alert is the only button");
    QPushButton* reset = alert.findChildren<QPushButton*>().first();
    check(reset->text() == "Clear Alert", "operator button label");
    alert.reject();
    alert.accept();
    alert.done(QDialog::Accepted);
    check(!alert.close(), "window close is rejected");
    QKeyEvent escape(QEvent::KeyPress, Qt::Key_Escape, Qt::NoModifier);
    QApplication::sendEvent(&alert, &escape);
    check(alert.isVisible() && writes == 0, "Escape and dialog dismissal do not close or clear alert");
    report(257);
    check(alert.isVisible(), "other word changes keep existing alert");
    report(1);
    check(alert.isVisible(), "external clear still requires operator acknowledgement");
    reset->click();
    check(!alert.isVisible() && writes == 1, "Clear Alert writes acknowledgement even for an already cleared signal");
    report(256);
    check(alert.isVisible(), "next activation alerts again");
    reset->click();
    check(writes == 2 && !reset->isEnabled() && alert.isVisible(), "reset waits for confirmation");
    reset->click();
    check(writes == 2, "pending reset prevents duplicate writes");
    report(0);
    check(!alert.isVisible(), "zero update closes popup");
    report(256);
    check(reset->isEnabled(), "new activation enables reset");
    connected = false;
    reset->click();
    check(alert.isVisible() && reset->isEnabled(), "unavailable PLC allows retry");
    connected = true;
    reset->click();
    QEventLoop loop;
    QTimer::singleShot(5500, &loop, &QEventLoop::quit);
    loop.exec();
    check(alert.isVisible() && reset->isEnabled(), "unconfirmed reset times out and allows retry");
    check(alert.findChild<QLabel*>()->text().contains("not confirmed"), "timeout explains failure");
    report(0);
    check(!alert.isVisible(), "late zero confirmation clears alert");
    std::cout << "All PLC bit alert tests passed (no PLC connection)." << std::endl;
    return 0;
}
