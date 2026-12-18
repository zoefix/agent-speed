#pragma once

#include <QByteArray>
#include <QImage>
#include <QString>

// SHARE 7: turns a card into a PNG and hands it on — the clipboard or a file. Linux has no system share menu.
namespace share {

QByteArray pngData(const QImage& image);
// PNG data plus an image object, so chat apps, editors and file managers each find a type they take.
void copyImage(const QImage& image);
// Asks where to save (the native dialog, PNG) and writes the file; false when cancelled or the write failed.
bool saveImage(const QImage& image, const QString& suggestedName);
// A name file managers take: no path separators or control characters, at most 120 characters.
QString safeFileName(const QString& name);

}  // namespace share
