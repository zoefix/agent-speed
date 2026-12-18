#include "share/share_export.hpp"

#include <QBuffer>
#include <QClipboard>
#include <QFileDialog>
#include <QGuiApplication>
#include <QMessageBox>
#include <QMimeData>
#include <QSaveFile>
#include <QStandardPaths>

namespace share {

QByteArray pngData(const QImage& image) {
    QByteArray data;
    QBuffer buffer(&data);
    buffer.open(QIODevice::WriteOnly);
    if (!image.save(&buffer, "PNG")) return {};
    return data;
}

void copyImage(const QImage& image) {
    auto* mime = new QMimeData;
    mime->setImageData(image);
    const auto png = pngData(image);
    if (!png.isEmpty()) mime->setData(QStringLiteral("image/png"), png);
    QGuiApplication::clipboard()->setMimeData(mime);
}

bool saveImage(const QImage& image, const QString& suggestedName) {
    QString folder = QStandardPaths::writableLocation(QStandardPaths::PicturesLocation);
    if (folder.isEmpty()) folder = QStandardPaths::writableLocation(QStandardPaths::HomeLocation);
    QString path = QFileDialog::getSaveFileName(nullptr, QString(), folder + QLatin1Char('/') + suggestedName, QStringLiteral("PNG (*.png)"));
    if (path.isEmpty()) return false;
    if (!path.endsWith(QStringLiteral(".png"), Qt::CaseInsensitive)) path += QStringLiteral(".png");
    const auto data = pngData(image);
    QSaveFile file(path);
    if (data.isEmpty() || !file.open(QIODevice::WriteOnly) || file.write(data) != data.size() || !file.commit()) {
        QMessageBox::warning(nullptr, QString(), file.errorString());
        return false;
    }
    return true;
}

QString safeFileName(const QString& name) {
    static const QString banned = QStringLiteral("/\\:?%*|\"<>");
    QString cleaned;
    for (const char32_t c : name.toUcs4()) {
        const auto category = QChar::category(c);
        const bool control = category == QChar::Other_Control || category == QChar::Other_Format ||
                             category == QChar::Separator_Line || category == QChar::Separator_Paragraph;
        if (control || (c < 0x80 && banned.contains(QChar(static_cast<char16_t>(c))))) cleaned += QLatin1Char('-');
        else cleaned += QString::fromUcs4(&c, 1);
    }
    const auto trimmable = [](QChar c) { return c == QLatin1Char('.') || c == QLatin1Char('\t') || c.category() == QChar::Separator_Space; };
    qsizetype start = 0, end = cleaned.size();
    while (start < end && trimmable(cleaned[start])) ++start;
    while (end > start && trimmable(cleaned[end - 1])) --end;
    cleaned = cleaned.mid(start, end - start);
    if (cleaned.isEmpty()) cleaned = QStringLiteral("Agent Speed");
    QString out;
    int count = 0;
    for (const char32_t c : cleaned.toUcs4()) {
        if (++count > 120) break;
        out += QString::fromUcs4(&c, 1);
    }
    return out;
}

}  // namespace share
