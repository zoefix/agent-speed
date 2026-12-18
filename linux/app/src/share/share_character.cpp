#include "share/share_character.hpp"

#include <QFile>
#include <QHash>
#include <QImageReader>
#include <QPainter>
#include <QPainterPath>

#include "agentspeed/character/pack.hpp"
#include "agentspeed/character/rig.hpp"
#include "agentspeed/share/still.hpp"
#include "share/share_style.hpp"
#include "strings.hpp"

namespace share {

namespace ac = agentspeed::character;

namespace {

constexpr qint64 kRigLimit = 64 << 20;

QString q(const std::string& s) { return QString::fromStdString(s); }

QImage loadImage(const std::filesystem::path& path) {
    QImageReader reader(QString::fromStdString(path.string()));
    reader.setAutoTransform(false);
    return reader.read();
}

QImage composeFromRig(const ac::InstalledCharacter& pack) {
    try {
        const auto folder = ac::Pack::resolve(pack.manifest.pose(ac::Band::Idle), pack.folder);
        QFile file(QString::fromStdString(ac::Pack::resolve("rig.json", folder).string()));
        if (!file.open(QIODevice::ReadOnly) || file.size() > kRigLimit) return {};
        const QByteArray text = file.readAll();
        const ac::Rig rig(ac::RigDocument::decode(std::string_view(text.constData(), static_cast<std::size_t>(text.size()))));
        const QImage atlas = loadImage(ac::Pack::resolve(rig.atlasFile, folder));
        if (atlas.isNull()) return {};
        return composeStill(rig, atlas);
    } catch (const std::exception& e) {
        qInfo("share: %s has no rest still (%s)", pack.id().c_str(), e.what());
        return {};
    }
}

}  // namespace

QImage composeStill(const ac::Rig& rig, const QImage& atlas) {
    const auto parts = agentspeed::share::restLayout(rig);
    if (!parts || atlas.isNull()) return {};
    QImage canvas(static_cast<int>(rig.canvasWidth), static_cast<int>(rig.canvasHeight), QImage::Format_ARGB32_Premultiplied);
    if (canvas.isNull()) return {};
    canvas.fill(Qt::transparent);
    const QImage source = atlas.convertToFormat(QImage::Format_ARGB32_Premultiplied);
    QPainter p(&canvas);
    p.setRenderHints(QPainter::Antialiasing | QPainter::SmoothPixmapTransform);
    for (const auto& part : *parts) {
        QPainterPath path;
        path.setFillRule(Qt::WindingFill);
        for (std::size_t t = 0; t + 2 < part.triangles.size(); t += 3) {
            for (int k = 0; k < 3; ++k) {
                const auto v = static_cast<std::size_t>(part.triangles[t + static_cast<std::size_t>(k)]) * 2;
                if (v + 1 >= part.vertices.size()) continue;
                const QPointF point(part.vertices[v], part.vertices[v + 1]);
                if (k == 0) path.moveTo(point);
                else path.lineTo(point);
            }
            path.closeSubpath();
        }
        QBrush brush(source);
        brush.setTransform(QTransform::fromTranslate(part.dx, part.dy));
        p.setOpacity(part.opacity);
        p.fillPath(path, brush);
    }
    p.end();
    return cropToContent(canvas);
}

QImage cropToContent(const QImage& image) {
    if (image.isNull()) return {};
    const QImage argb = image.convertToFormat(QImage::Format_ARGB32_Premultiplied);
    int minX = argb.width(), minY = argb.height(), maxX = -1, maxY = -1;
    for (int y = 0; y < argb.height(); ++y) {
        const auto* line = reinterpret_cast<const QRgb*>(argb.constScanLine(y));
        for (int x = 0; x < argb.width(); ++x) {
            if (qAlpha(line[x]) <= 8) continue;
            minX = std::min(minX, x);
            maxX = std::max(maxX, x);
            minY = std::min(minY, y);
            maxY = std::max(maxY, y);
        }
    }
    if (maxX < minX || maxY < minY) return {};
    return argb.copy(minX, minY, maxX - minX + 1, maxY - minY + 1);
}

QImage characterStill(const ac::InstalledCharacter& pack) {
    // Rendered portraits by pack, folder and version: a card switching back and forth never composes twice.
    static QHash<QString, QImage> cache;
    const QString key = q(pack.id()) + QLatin1Char('#') + QString::number(pack.manifest.packVersion) + QLatin1Char('#') +
                        QString::fromStdString(pack.folder.string());
    if (const auto it = cache.constFind(key); it != cache.constEnd()) return *it;
    QImage image = composeFromRig(pack);
    if (image.isNull()) {
        try {
            image = cropToContent(loadImage(ac::Pack::resolve(pack.manifest.preview, pack.folder)));
        } catch (const std::exception&) {
        }
    }
    if (!image.isNull()) cache.insert(key, image);
    return image;
}

std::optional<CharacterArt> artFor(const ac::InstalledCharacter& pack, const Strings& strings) {
    const QImage image = characterStill(pack);
    if (image.isNull()) return std::nullopt;
    const auto& m = pack.manifest;
    const auto rgb = ac::CharacterManifest::rgb(m.accent);
    const QColor accent = rgb ? QColor::fromRgbF(static_cast<float>(rgb->r), static_cast<float>(rgb->g), static_cast<float>(rgb->b))
                              : kDefaultAccent;
    return CharacterArt{q(pack.id()), image, accent, q(m.name.localized(strings.language().toStdString()))};
}

}  // namespace share
