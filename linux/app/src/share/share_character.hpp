#pragma once

#include <QColor>
#include <QImage>
#include <QString>
#include <optional>

#include "agentspeed/character/store.hpp"

class Strings;

namespace agentspeed::character {
class Rig;
}

// SHARE 4: the character a card shows, already composed.
namespace share {

struct CharacterArt {
    QString id;
    QImage image;
    QColor accent;
    // The caption under the figure (SHARE 4): the name in the app language, nothing else.
    QString name;
    bool operator==(const CharacterArt& o) const {
        return id == o.id && image.cacheKey() == o.image.cacheKey() && accent == o.accent && name == o.name;
    }
};

// The idle rig at rest at its full canvas resolution, cropped to its visible pixels; the pack's preview (cropped) when
// a part does not sit on the atlas by a plain offset or the rig does not load. Cached per pack id and version.
QImage characterStill(const agentspeed::character::InstalledCharacter& pack);
// Each visible part's atlas pixels clipped to its triangles at its rest offset; null when the rig is not a plain atlas
// layout.
QImage composeStill(const agentspeed::character::Rig& rig, const QImage& atlas);
// The image cut to the pixels with alpha above 8/255; null when none.
QImage cropToContent(const QImage& image);
std::optional<CharacterArt> artFor(const agentspeed::character::InstalledCharacter& pack, const Strings& strings);

}  // namespace share
