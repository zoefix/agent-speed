#pragma once

#include <QImage>

#include "share/share_character.hpp"
#include "share/share_content.hpp"

class QPainter;

// SHARE 6: the card, 540 × 675 pt of dark smoked glass; the character's color lights it from behind her.
namespace share {

// Paints the card in card points; `scale` is device pixels per point (the figure is resampled once for it).
void paintCard(QPainter& p, const CardContent& content, const CharacterArt* art, double scale);
// The card as an opaque image: 1080 × 1350 px at the export scale of 2.
QImage renderCard(const CardContent& content, const CharacterArt* art, double scale = 2);

}  // namespace share
