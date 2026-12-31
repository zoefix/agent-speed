#include "orb/orb_window.hpp"

#include "title_themes.hpp"

#include <QOpenGLContext>

#include <QAccessible>
#include <QActionGroup>
#include <QCursor>
#include <QDateTime>
#include <QEnterEvent>
#include <QGuiApplication>
#include <QHash>
#include <QMenu>
#include <QMouseEvent>
#include <QOpenGLFramebufferObject>
#include <QRegularExpression>
#include <QScreen>
#include <QSettings>
#include <tuple>
#include <QStyleHints>
#include <QSurfaceFormat>
#include <QToolTip>
#include <QVariantAnimation>
#include <algorithm>
#include <cmath>

#include "appearance.hpp"
#include "characters/character_library.hpp"
#include "orb/character/character_assets.hpp"
#include "orb/character/character_style.hpp"
#include "orb/character/screen_lock.hpp"
#include "format.hpp"
#include "heat.hpp"
#include "source_colors.hpp"
#include "orb/align_guide.hpp"
#include "orb/body.hpp"
#include "orb/x11.hpp"
#include "orbs/orbs_store.hpp"
#include "strings.hpp"

namespace orb {

namespace {

constexpr double kPi = 3.14159265358979323846;
constexpr double kSizes[] = {112, 148, 196};
constexpr double kSnapReach = 24, kSnapMargin = 12;
constexpr double kStyleFade = 0.25;
constexpr const char* kTitleKeys[Gauge::kTitles] = {
    "title.walk",       "title.bicycle", "title.ebike",   "title.motorcycle", "title.car",
    "title.sportsCar",  "title.bulletTrain", "title.raceCar", "title.maglev",  "title.jetliner",
    "title.fighterJet", "title.hypersonic",  "title.rocket"};

QString fill(QString text, const QStringList& args) {
    for (const auto& arg : args) {
        const auto at = text.indexOf(QRegularExpression(QStringLiteral("%[d@]")));
        if (at < 0) break;
        text.replace(at, 2, arg);
    }
    return text;
}

}  // namespace

void OrbWindow::Envelope::step(double target, double dt, double timeConstant) {
    if (timeConstant <= 0) {
        value = target;
        return;
    }
    value += (target - value) * (1 - std::exp(-dt / timeConstant));
    if (std::abs(target - value) < 0.0005) value = target;
}

OrbWindow::OrbWindow(const Strings& strings, const QString& id) : QOpenGLWindow(NoPartialUpdate), strings_(strings), id_(id) {
    QSurfaceFormat format;
    format.setRenderableType(QSurfaceFormat::OpenGL);
    format.setVersion(3, 3);
    format.setProfile(QSurfaceFormat::CoreProfile);
    format.setAlphaBufferSize(8);
    format.setDepthBufferSize(0);
    format.setStencilBufferSize(0);
    setFormat(format);
    setTitle(strings.t(QStringLiteral("app.name")));
    clock_.start();
    style_ = Style::make(styleKind_);
    blur_ = x11::blurSupported();
    applyFlags();
    resize(qCeil(side()), qCeil(side()));

    frameTimer_.setTimerType(Qt::PreciseTimer);
    connect(&frameTimer_, &QTimer::timeout, this, [this] { update(); });
    wakeTimer_.setSingleShot(true);
    connect(&wakeTimer_, &QTimer::timeout, this, [this] { requestFrame(); });
    unitTimer_.setSingleShot(true);
    connect(&unitTimer_, &QTimer::timeout, this, [this] {
        emit editRequested(id_, QStringLiteral("unit"), unit_ == QLatin1String("cost") ? QStringLiteral("tokens") : QStringLiteral("cost"));
    });
    follow_.setInterval(16);
    connect(&follow_, &QTimer::timeout, this, &OrbWindow::follow);
    figureTimer_.setSingleShot(true);
    connect(&figureTimer_, &QTimer::timeout, this, &OrbWindow::figureDue);
    characterLive_->pointer = [this] { return pointerLocal(); };
    (void)ScreenLock::shared();
    hintTimer_.setSingleShot(true);
    connect(&hintTimer_, &QTimer::timeout, this, [this] {
        if (unitHover_) QToolTip::showText(QCursor::pos(), strings_.t(QStringLiteral("orbs.unit.toggleHint")));
    });
    connect(&Appearance::instance(), &Appearance::changed, this, [this] {
        bodyDirty_ = true;
        dressTuck();
        requestFrame();
    });
}

OrbWindow::~OrbWindow() {
    characterLive_->pointer = nullptr;
    if (glReady_) {
        makeCurrent();
        renderer_.release();
        doneCurrent();
    }
}

void OrbWindow::placeAt(QPointF globalCenter, std::optional<tuck::Edge> tuckEdge) {
    ++placements_;
    setPosition((globalCenter - center()).toPoint());
    tuckEdge_ = tuckEdge;
    refreshTuck();
}

bool OrbWindow::dark() const {
    return forcedDark_ || Appearance::instance().dark();
}

led::Effects OrbWindow::effects() const { return led::Effects::make(effectsLevel_, diameter_ < 120); }

bool OrbWindow::insideDisc(QPointF local) const {
    const QPointF d = local - center();
    if (isCharacter()) return agentspeed::character::footprint::characterContains(d.x(), d.y(), footprint(), 0.03 * hover_.value * footprint() / 2);
    return std::hypot(d.x(), d.y()) <= diameter_ / 2 * (1 + 0.03 * hover_.value);
}

void OrbWindow::setCharacters(CharacterLibrary* characters) {
    characters_ = characters;
    if (characters_) connect(&CharacterAssets::shared(), &CharacterAssets::ready, this, [this] { requestFrame(); });
}

bool OrbWindow::intelEnabled() const {
    if (isCharacter()) return characterReadouts_.intelligence || characterReadouts_.thinking || characterReadouts_.latency;
    return traffic_ == QLatin1String("intelligence");
}

// A `character` orb's network card follows `traffic` for its scope: `machine`, else the orb's agents (DESIGN 2a.6).
QString OrbWindow::networkScope() const {
    if (!isCharacter()) return traffic_;
    if (!characterReadouts_.network) return QStringLiteral("off");
    return traffic_ == QLatin1String("machine") ? QStringLiteral("machine") : QStringLiteral("sources");
}

void OrbWindow::resizeToFootprint(QPointF discCenter, double footprintBefore) {
    // An orb that tucks stays docked to its edges, and so level with its handle.
    if (tuckAtEdge_) {
        const QRectF usable = usableArea(discCenter);
        discCenter = tuck::redocked(discCenter, footprintBefore / 2, usable, footprint() / 2, usable);
    }
    resize(qCeil(side()), qCeil(side()));
    ++placements_;
    setPosition((discCenter - center()).toPoint());
    bodyDirty_ = true;
    applyShape();
    refreshTuck();
}

void OrbWindow::applyFlags() {
    Qt::WindowFlags flags = Qt::Tool | Qt::FramelessWindowHint | Qt::NoDropShadowWindowHint | Qt::WindowDoesNotAcceptFocus;
    if (alwaysOnTop_) flags |= Qt::WindowStaysOnTopHint;
    if (clickThrough_) flags |= Qt::WindowTransparentForInput;
    if (flags == this->flags()) return;
    const bool wasVisible = isVisible();
    setFlags(flags);
    if (wasVisible) {
        show();
        QTimer::singleShot(60, this, [this] { applyShape(); });
    }
}

void OrbWindow::applyShape() {
    if (!clickThrough_) {
        if (isCharacter()) {
            const auto box = agentspeed::character::footprint::characterBounds(footprint());
            x11::setInputRect(this, QRectF(center().x() + box.x, center().y() + box.y, box.width, box.height));
        } else {
            x11::setInputDisc(this, center(), diameter_ / 2);
        }
    }
    // No blur behind a character (an empty region would blur the whole window, so a speck stays).
    if (blur_) x11::setBlurDisc(this, isCharacter() ? QPointF(1, 1) : center(), isCharacter() ? 0.5 : diameter_ / 2 - 0.5);
    x11::skipTaskbar(this);
}

// QOpenGLWindow cannot paint without a context (an offscreen platform, a missing driver) and crashes inside Qt when it
// tries: the orb is only shown where a context can be made.
bool OrbWindow::openGLAvailable() const {
    static const bool available = [this] {
        QOpenGLContext context;
        context.setFormat(format());
        return context.create();
    }();
    return available;
}

void OrbWindow::setShown(bool visible) {
    if (visible != shown_) {
        // An orb the user hides is no longer away; turning its visible or the master switch on brings back an orb hidden
        // when idle and starts its 60 s again.
        away_ = false;
        if (visible) {
            idle_.rearmHide(now());
            updateIdle(true);
        }
    }
    shown_ = visible;
    // Hidden, it has no edge handle either.
    refreshTuck();
    const bool onScreen = visible && !away_ && !tuck_.away();
    if (onScreen == isVisible()) return;
    if (onScreen && !openGLAvailable()) {
        qWarning("the floating orb needs OpenGL, which is not available here");
        return;
    }
    if (onScreen) {
        showInPlace();
        refreshTuck();
    } else {
        hide();
        frameTimer_.stop();
        wakeTimer_.stop();
    }
}

// Shows the window where it is placed: some window managers place a window anew when it is mapped again, so a move that
// is not ours within the first 60 ms is undone.
void OrbWindow::showInPlace() {
    const QPoint at = position();
    const int placement = placements_;
    resumePending_ = true;
    show();
    QTimer::singleShot(60, this, [this, at, placement] {
        applyShape();
        if (isVisible() && placement == placements_ && !dragging_ && !snap_ && !follow_.isActive() && position() != at) setPosition(at);
    });
}

void OrbWindow::apply(const OrbConfig& config, const QString& name, int redline) {
    name_ = name;
    const bool readoutsChanged = config.characterReadouts != characterReadouts_ || config.character != characterLock_;
    characterLock_ = config.character;
    characterReadouts_ = config.characterReadouts;
    setStyle(config.style);
    setDiameter(config.size);
    if (config.alwaysOnTop != alwaysOnTop_ || config.clickThrough != clickThrough_) {
        alwaysOnTop_ = config.alwaysOnTop;
        clickThrough_ = config.clickThrough;
        if (clickThrough_) {
            figureClick_.cancel();
            figureTimer_.stop();
        }
        applyFlags();
    }
    opacity_ = config.opacity;
    tuckAtEdge_ = config.tuckAtEdge;
    idle_.configure(config.fadeWhenIdle, config.hideWhenIdle, now());
    const QStringList sources = config.sources.value_or(QStringList());
    const QString theme = config.titleTheme.value_or(QString());
    const bool changed = sources != sources_ || config.unit != unit_ || theme != theme_ || config.traffic != traffic_ ||
                         std::abs(gauge_.redline() - redline) > 0.5;
    sources_ = sources;
    const bool unitChanged = config.unit != unit_ && !labelText_.isEmpty();
    unit_ = config.unit;
    theme_ = theme;
    traffic_ = config.traffic;
    gauge_.setRedline(redline);
    applyOpacity();
    updateIdle();
    dressTuck();
    refreshTuck();
    updateLabel();
    if (unitChanged) announceUnit();
    if (changed || readoutsChanged) requestFrame();
}

void OrbWindow::setQuota(const QVariantList& items) {
    auto next = CharacterQuota::of(items, strings_);
    if (*next.sources == *characterQuota_.sources && next.spoken == characterQuota_.spoken) return;
    characterQuota_ = std::move(next);
    if (!isCharacter()) return;
    updateLabel();
    requestFrame();
}

// DESIGN 9 Accessibility: a unit change is announced once (`a11y.unitChanged`).
void OrbWindow::announceUnit() {
#if QT_VERSION >= QT_VERSION_CHECK(6, 8, 0)
    const QString name = unit_ == QLatin1String("cost") ? fill(strings_.t(QStringLiteral("cost.unitPerSecond")), {costSymbol_.isEmpty() ? QStringLiteral("$") : costSymbol_})
                                                         : strings_.t(QStringLiteral("unit.tokS"));
    QAccessibleAnnouncementEvent event(this, fill(strings_.t(QStringLiteral("a11y.unitChanged")), {name}));
    event.setPoliteness(QAccessible::AnnouncementPoliteness::Assertive);
    QAccessible::updateAccessibility(&event);
#endif
}

// DESIGN 9 Switching: the pointer over the unit raises it, and after 0.8 s shows `orbs.unit.toggleHint`.
void OrbWindow::setUnitHover(bool on) {
    if (on == unitHover_) return;
    unitHover_ = on;
    if (on) {
        hintTimer_.start(800);
    } else {
        hintTimer_.stop();
        QToolTip::hideText();
    }
    requestFrame();
}

void OrbWindow::setHighlighted(bool on) {
    if (on == highlighted_) return;
    highlighted_ = on;
    requestFrame();
    refreshTuck();
}

void OrbWindow::setMenuOpen(bool open) {
    menuOpen_ = open;
    refreshTuck();
}

void OrbWindow::setChipShown(bool shown) {
    if (shown == chipShown_) return;
    chipShown_ = shown;
    refreshTuck();
}

// The orb's opacity, × 55 % while every source is unavailable, × the fade or the hide when idle, × what the way into its
// edge handle leaves (DESIGN 2, 2b).
void OrbWindow::applyOpacity() {
    const double opacity = opacity_ * (unavailable_.isEmpty() ? 1.0 : 0.55) * fadeMotion_.factor() * hideMotion_.factor() * tuckShare_;
    // Exact, so a fade ends at its value (the 0.12 s return's last step is smaller than any threshold).
    if (QWindow::opacity() != opacity) setOpacity(opacity);
}

// Fade and hide when idle (DESIGN 2): the orb's tier idle for 60 s. Activity brings it back, and so do hover, the pointer
// at its edge handle and a drag while it is on the screen.
void OrbWindow::updateIdle(bool cut) {
    const bool wasHidden = idle_.hidden();
    if (!idle_.update(gauge_.tier() == Tier::Idle, hovered_ || dragging_ || tuck_.pointed(), !away_, now())) return;
    fadeMotion_.setFaded(idle_.faded(), cut);
    if (idle_.hidden() == wasHidden) return;
    // Tucked away there is no orb to fade out: it goes at once, and its handle with it.
    const bool wasTucked = tuck_.tucked();
    if (!idle_.hidden()) comeBack();
    refreshTuck();
    hideMotion_.setHidden(idle_.hidden(), cut || wasTucked);
    emit idleHiddenChanged(id_);
}

// Hide when idle faded the orb out (DESIGN 2): the window leaves the screen, so nothing is drawn and the pointer passes
// through; its position, its place among the orbs and its sources stay.
void OrbWindow::leave() {
    if (away_ || !shown_ || !idle_.hidden()) return;
    away_ = true;
    hide();
    frameTimer_.stop();
    wakeTimer_.stop();
    emit idleHiddenChanged(id_);
}

// Back on the screen at its place, at 0 until the return brings its own opacity.
void OrbWindow::comeBack() {
    if (!away_) return;
    away_ = false;
    if (shown_ && openGLAvailable()) showInPlace();
}

// ---- tuck into the edge (DESIGN 2)

// Where the orb rests, whether it may go into the edge there, what keeps it out, and the pointer.
void OrbWindow::refreshTuck() {
    const bool moving = dragging_ || follow_.isActive() || (snap_ && snap_->state() == QAbstractAnimation::Running);
    std::optional<tuck::Place> place;
    // A click-through orb takes no pointer, so none could keep it out once it came back.
    if (tuckAtEdge_ && !clickThrough_ && !moving) place = tuck::restingPlace(tuckEdge_, discCenter(), diameter() / 2);
    tuck_.update({place, shown_ && !away_ && !idle_.hidden(), moving || menuOpen_ || chipShown_ || highlighted_, pointerInside_ || hovered_});
}

// The window stays where it is: its picture shrinks into the handle, which lies in the window's margin.
void OrbWindow::drawTucking(const tuck::Place& place, const tuck::Frame& frame) {
    const double r = diameter() / 2;
    const QRectF disc(center().x() - r, center().y() - r, 2 * r, 2 * r);
    picture_ = frame.drawn == place.body ? QRectF()
                                         : tuck::pictureIn(QRectF(0, 0, side(), side()), disc, frame.drawn.translated(disc.topLeft() - place.body.topLeft()));
    tuckShare_ = frame.windowShare;
    applyOpacity();
    requestFrame();
}

void OrbWindow::leaveForHandle() {
    pointerInside_ = false;
    hide();
    frameTimer_.stop();
    wakeTimer_.stop();
}

void OrbWindow::returnFromHandle() {
    if (shown_) showInPlace();
}

void OrbWindow::tuckChanged() { emit tuckedChanged(id_); }

void OrbWindow::handlePointed() { updateIdle(); }

// Just inside the shape of applyShape(), so that rounding leaves no gap around it.
QRegion OrbWindow::pointerRegion() const {
    const QPointF c = discCenter();
    if (isCharacter()) {
        const auto box = agentspeed::character::footprint::characterBounds(footprint());
        return QRectF(c.x() + box.x, c.y() + box.y, box.width, box.height).toRect().adjusted(1, 1, -1, -1);
    }
    const double r = diameter_ / 2 - 2;
    return QRegion(QRectF(c.x() - r, c.y() - r, 2 * r, 2 * r).toRect(), QRegion::Ellipse);
}

tuck::Reading OrbWindow::handleReading() const {
    if (gauge_.tier() == Tier::Idle) return {};
    return {heat::of(gauge_.value(), gauge_.redline()), gauge_.tier() >= Tier::Overdrive};
}

// DESIGN 7: the orb's name, or the app's for a single orb of all sources, and its speed.
QString OrbWindow::handleLabel() const {
    const QString speed = unavailable_.isEmpty() ? format::speed(gauge_.value()) : QStringLiteral("–");
    return strings_.fmt(QStringLiteral("a11y.tuck.handle"), {name_.isEmpty() ? strings_.t(QStringLiteral("app.name")) : name_, speed});
}

void OrbWindow::dressTuck() { tuck_.dress(alwaysOnTop_, opacity_, dark()); }

void OrbWindow::setDiameter(double diameter) {
    diameter = std::clamp(diameter, 64.0, 240.0);
    if (std::abs(diameter - diameter_) < 0.01) return;
    const QPointF discCenter = QPointF(position()) + center();
    const double footprintBefore = footprint();
    diameter_ = diameter;
    resizeToFootprint(discCenter, footprintBefore);
    requestFrame();
}

void OrbWindow::setEffectsLevel(int level) {
    level = std::clamp(level, 0, 3);
    if (level == effectsLevel_) return;
    effectsLevel_ = level;
    requestFrame();
}

QString OrbWindow::titleText(int index) const {
    if (titles_) {
        const auto text = titles_->title(index < 0 || index >= Gauge::kTitles ? 0 : index + 1, theme_);
        // Latin is upper-case on the orb when the app speaks English (custom text as typed otherwise).
        return strings_.language() == QLatin1String("en") ? text.toUpper() : text;
    }
    if (index < 0 || index >= Gauge::kTitles) return strings_.t(QStringLiteral("tier.idle"));
    return strings_.t(QString::fromLatin1(kTitleKeys[index]));
}

void OrbWindow::setTitles(const TitleThemes* titles) {
    titles_ = titles;
    if (titles_) connect(titles_, &TitleThemes::changed, this, [this] { requestFrame(); });
}

// The outgoing and incoming instruments crossfade for 0.25 s (DESIGN 2a, Style change); every style shares one size
// range, so the size stays.
void OrbWindow::setStyle(const QString& key) {
    const StyleKind kind = styleFromKey(key);
    if (kind == styleKind_) return;
    const double t = now();
    const QPointF discCenter = QPointF(position()) + center();
    const double footprintBefore = footprint();
    outgoing_ = std::move(style_);
    style_ = Style::make(kind);
    styleKind_ = kind;
    // Changing to or from `character` resizes the orb like a size change; the crossfade would span two sizes.
    if (std::abs(footprint() - footprintBefore) > 0.01) {
        outgoing_.reset();
        resizeToFootprint(discCenter, footprintBefore);
    }
    styleChangedAt_ = t;
    bodyDirty_ = true;
    bodyCrossfade_ = true;
    resumeStyle_ = true;
    requestFrame();
}

double OrbWindow::styleMix(double time) const {
    if (!outgoing_) return 1;
    return std::clamp((time - styleChangedAt_) / kStyleFade, 0.0, 1.0);
}

namespace {

double smoothstep(double x) {
    x = std::clamp(x, 0.0, 1.0);
    return x * x * (3 - 2 * x);
}

double ramp(double value, double target, double dt, double seconds) {
    const double step = dt / seconds;
    return value < target ? std::min(target, value + step) : std::max(target, value - step);
}

}  // namespace

// DESIGN 10 Intelligence readout: visible while 智力 has a value or an agent generates, fading out 10 s after neither;
// 思考 hides 3 s after it reads 0 and the 智力 line glides to the single-line position.
void OrbWindow::stepIntel(double time, double dt) {
    const bool enabled = intelEnabled();
    if (enabled && (intelForm_ != 0 || intelGenerating_)) intelLastActive_ = time;
    const double target = enabled && time - intelLastActive_ < 10 ? 1 : 0;
    intelOpacity_ = ramp(intelOpacity_, target, dt, target > intelOpacity_ ? 0.25 : 0.6);
    const bool zero = thinkingText_.isEmpty() || thinkingText_ == QLatin1String("0");
    if (!zero) thinkingZeroSince_ = -1;
    else if (thinkingZeroSince_ < 0) thinkingZeroSince_ = time;
    const double shown = zero && time - thinkingZeroSince_ >= 3 ? 0 : 1;
    thinkingOpacity_ = ramp(thinkingOpacity_, shown, dt, 0.25);
    glide_ = ramp(glide_, 1 - shown, dt, 0.3);
    const double netTarget = netAvailable_ && time - netLastActive_ < 10 ? 1 : 0;
    netOpacity_ = ramp(netOpacity_, netTarget, dt, netTarget > netOpacity_ ? 0.25 : 0.6);
    const double costTarget = isCharacter() && !costCardNumber_.isEmpty() && time - costLastActive_ < 10 ? 1 : 0;
    costOpacity_ = ramp(costOpacity_, costTarget, dt, costTarget > costOpacity_ ? 0.25 : 0.6);
    characterReadings_.step(time, dt);
    unitHoverAmount_ = ramp(unitHoverAmount_, unitHover_ ? 1 : 0, dt, 0.15);
}

// The 性能 integer on screen at `time`: the count's intermediate value while one runs (easeOutCubic).
qint64 OrbWindow::countedValue(double time, qint64 value) const {
    const double into = time - countStart_;
    if (value < 0 || countTo_ != value || into < 0 || into >= countDuration_) return value;
    const double u = into / countDuration_;
    return countFrom_ + std::llround(static_cast<double>(countTo_ - countFrom_) * (1 - std::pow(1 - u, 3)));
}

IntelReadout OrbWindow::intelContent(double time) const {
    IntelReadout in;
    in.opacity = intelOpacity_;
    in.glyph = strings_.t(QStringLiteral("intel.glyph"));
    in.thinkingGlyph = strings_.t(QStringLiteral("intel.thinking.glyph"));
    in.thinking = thinkingText_.isEmpty() ? QStringLiteral("0") : thinkingText_;
    in.unit = strings_.t(QStringLiteral("unit.tokS"));
    in.thinkingOpacity = thinkingOpacity_;
    in.glide = smoothstep(glide_);
    qint64 value = intelShown_;
    in.form = intelForm_;
    if (value < 0 && intelLast_ >= 0 && intelOpacity_ > 0 && intelEnabled() && time - intelLastActive_ >= 10) {
        value = intelLast_;  // the quiet fade keeps the last score
        in.form = 2;
    }
    value = countedValue(time, value);
    in.number = value >= 0 ? format::perfCompact(value) : QStringLiteral("–");
    in.provisional = intelProvisional_ && value >= 0;
    const double fade = time - numberFadeStart_;
    in.numberAlpha = fade >= 0 && fade < 0.15 ? fade / 0.15 : 1;
    return in;
}

bool OrbWindow::intelBusy(double time) const {
    const bool enabled = intelEnabled();
    const double target = enabled && time - intelLastActive_ < 10 ? 1 : 0;
    const bool zero = thinkingText_.isEmpty() || thinkingText_ == QLatin1String("0");
    const double shown = zero && thinkingZeroSince_ >= 0 && time - thinkingZeroSince_ >= 3 ? 0 : 1;
    const double netTarget = netAvailable_ && time - netLastActive_ < 10 ? 1 : 0;
    const double costTarget = isCharacter() && !costCardNumber_.isEmpty() && time - costLastActive_ < 10 ? 1 : 0;
    return std::abs(netOpacity_ - netTarget) > 0.001 || std::abs(costOpacity_ - costTarget) > 0.001 || std::abs(unitHoverAmount_ - (unitHover_ ? 1 : 0)) > 0.001 ||
           std::abs(intelOpacity_ - target) > 0.001 || std::abs(thinkingOpacity_ - shown) > 0.001 ||
           std::abs(glide_ - (1 - shown)) > 0.001 ||
           (time - countStart_ >= 0 && time - countStart_ < countDuration_) || (time - numberFadeStart_ >= 0 && time - numberFadeStart_ < 0.15) ||
           (isCharacter() && characterReadings_.busy(time));
}

double OrbWindow::nextIntelWake(double time) const {
    double wake = -1;
    const auto consider = [&](double at) {
        if (at > time && (wake < 0 || at < wake)) wake = at;
    };
    if (netOpacity_ > 0) consider(netLastActive_ + 10);
    if (costOpacity_ > 0) consider(costLastActive_ + 10);
    if (isCharacter()) consider(characterReadings_.nextWake(time));
    if (!intelEnabled()) return wake;
    if (intelOpacity_ > 0) consider(intelLastActive_ + 10);
    if (thinkingZeroSince_ >= 0 && thinkingOpacity_ > 0) consider(thinkingZeroSince_ + 3);
    return wake;
}

void OrbWindow::applySnapshot(const QVariantMap& snap) {
    const double t = now();
    const int tierBefore = static_cast<int>(gauge_.tier());
    const int titleBefore = gauge_.title();
    // Every source unavailable (DESIGN 2b): the instrument rests, the value reads – and the title explains.
    const QString unavailable = snap.value(QStringLiteral("unavailable")).toString();
    const bool dimChanged = unavailable != unavailable_;
    unavailable_ = unavailable;
    unavailableSources_.clear();
    for (const auto& item : snap.value(QStringLiteral("sourceStates")).toList()) {
        const auto row = item.toMap();
        if (!row.value(QStringLiteral("status")).toString().isEmpty()) unavailableSources_.push_back(row.value(QStringLiteral("source")).toString());
    }
    gauge_.update(unavailable_.isEmpty() ? snap.value(QStringLiteral("liveOutput")).toDouble() : 0.0, t);
    updateIdle();
    tuck_.readingChanged();
    if (dimChanged) applyOpacity();
    const auto e = effects();
    bool events = false;
    for (const auto& item : snap.value(QStringLiteral("completions")).toList()) {
        const auto c = item.toMap();
        if (!e.pulses) break;
        const double output = c.value(QStringLiteral("output")).toDouble();
        const double speed = c.value(QStringLiteral("speed"), -1).toDouble();
        const double strength = std::clamp(std::log10(std::max(1.0, output)) / 3.4, 0.3, 1.0);
        const double heat = std::max(heat::of(speed >= 0 ? speed : gauge_.value(), gauge_.redline()), 0.08);
        if (t - lastPulse_ < 0.15) continue;
        lastPulse_ = t;
        style_->pulse(t, strength, heat);
        if (wavePulses_.size() >= 4) wavePulses_.erase(wavePulses_.begin());
        wavePulses_.push_back({t, strength, heat});
        flare_.value = std::max(flare_.value, strength);
        events = true;
    }
    if (snap.value(QStringLiteral("newPeak")).toBool() && isCharacter()) characterLive_->notePeak();
    if (snap.value(QStringLiteral("newPeak")).toBool() && e.celebrate) {
        peakStart_ = t;
        style_->celebrate(t);
        events = true;
    }
    const auto agents = snap.value(QStringLiteral("agents")).toList();
    atLeast_ = false;
    if (!unavailable_.isEmpty()) {
        valueText_ = QStringLiteral("–");
        info_.clear();
    } else if (unit_ == QLatin1String("cost") && !isCharacter()) {
        // DESIGN 9 Orb: the live cost rate of the orb's sources; – when nothing is priced, 0 for subscriptions only.
        const bool unknown = snap.value(QStringLiteral("costUnknown")).toBool();
        const bool subscriptions = snap.value(QStringLiteral("costSubscriptionOnly")).toBool();
        // Without a unit line (`minimal`, orbs below 96 pt) the value carries the symbol.
        const bool unitLine = styleKind_ != StyleKind::Minimal && diameter_ >= ReadoutLayout::kUnitFloor;
        valueText_ = unknown         ? QStringLiteral("–")
                     : subscriptions ? QStringLiteral("0")
                                     : snap.value(unitLine ? QStringLiteral("costNumber") : QStringLiteral("costInline")).toString();
        atLeast_ = !unknown && !subscriptions && snap.value(QStringLiteral("costPartial")).toBool() && valueText_ != QLatin1String("0");
        if (subscriptions) {
            info_ = strings_.t(QStringLiteral("cost.subscriptionOnly"));
        } else if (unknown) {
            // Up to two model names of the orb's agents, then +n.
            QStringList models;
            for (const auto& a : agents) {
                const QString model = a.toMap().value(QStringLiteral("model")).toString();
                if (!model.isEmpty() && !models.contains(model)) models.push_back(model);
            }
            QString names = models.mid(0, 2).join(strings_.t(QStringLiteral("list.separator")));
            if (models.size() > 2) names += QStringLiteral(" +%1").arg(models.size() - 2);
            info_ = fill(strings_.t(QStringLiteral("cost.unknownModels")), {names});
        } else if (atLeast_) {
            info_ = strings_.t(QStringLiteral("cost.partial"));
        } else {
            info_ = fill(strings_.t(QStringLiteral("cost.today.summary")),
                         {snap.value(QStringLiteral("costTodayText")).toString(), QString::number(agents.size())});
        }
        costSymbol_ = snap.value(QStringLiteral("costSymbol")).toString();
        currency_ = snap.value(QStringLiteral("costCurrency")).toString();
    } else {
        valueText_ = snap.value(QStringLiteral("liveText")).toString();
        info_ = fill(strings_.t(QStringLiteral("today.summary")),
                     {snap.value(QStringLiteral("todayOutputText")).toString(), QString::number(agents.size())});
    }
    if (valueText_ != shownValue_) {
        previousValue_ = shownValue_;
        valueChangedAt_ = t;
        valueRising_ = gauge_.value() >= shownNumber_;
        shownValue_ = valueText_;
        shownNumber_ = gauge_.value();
    }
    if (t - labelAt_ >= 1) updateLabel();
    agents_.clear();
    QString key = valueText_;
    for (const auto& a : agents) {
        const auto row = a.toMap();
        if (row.value(QStringLiteral("phase")).toString() != QLatin1String("generating")) continue;
        const QString source = row.value(QStringLiteral("source")).toString();
        agents_.push_back(sourceColor(source));
        key += source;
    }
    key += QString::number(static_cast<int>(gauge_.tier())) + QString::number(gauge_.title()) + unavailable_ + unavailableSources_.join(QLatin1Char(','));
    // 性能 and 思考 of the orb's agents: the first score set (every enabled source while there is one orb).
    const auto sets = snap.value(QStringLiteral("scoreSets")).toList();
    const auto set = sets.isEmpty() ? QVariantMap() : sets.front().toMap();
    const auto form = set.value(QStringLiteral("form")).toString();
    intelForm_ = form == QLatin1String("live") ? 1 : form == QLatin1String("resting") ? 2 : 0;
    const qint64 shown = set.value(QStringLiteral("shown"), -1).toLongLong();
    if (shown != intelShown_) {
        // DESIGN 12 Motion: a change by at least 1 % and 3 counts, up or down, from the value on screen; none ↔ a value
        // crossfades.
        const auto onScreen = countedValue(t, intelShown_);
        if (shown >= 0 && onScreen >= 0 && std::llabs(shown - onScreen) >= std::max<qint64>(3, (onScreen + 99) / 100)) {
            countFrom_ = onScreen;
            countTo_ = shown;
            countStart_ = t;
            const double ratio = std::abs(std::log2(static_cast<double>(std::max<qint64>(shown, 1)) / static_cast<double>(std::max<qint64>(onScreen, 1))));
            countDuration_ = std::clamp(0.3 + 0.35 * ratio, 0.3, 0.7);
        } else if ((shown >= 0) != (intelShown_ >= 0)) {
            numberFadeStart_ = t;
        }
        intelShown_ = shown;
    }
    if (shown >= 0) intelLast_ = shown;
    intelProvisional_ = set.value(QStringLiteral("provisional")).toBool();
    intelWords_ = set.value(QStringLiteral("words")).toString();
    intelGenerating_ = set.value(QStringLiteral("generating")).toBool();
    thinkingText_ = set.value(QStringLiteral("thinkingText")).toString();
    if (intelEnabled()) {
        key += QString::number(intelForm_) + QString::number(shown) + (intelProvisional_ ? QStringLiteral("p") : QString()) + thinkingText_ +
               (intelGenerating_ ? QStringLiteral("g") : QString());
    }
    // The network readout: the orb's sources (every enabled source while there is one orb) or this computer.
    const auto traffic = snap.value(QStringLiteral("traffic")).toMap();
    const QString scope = networkScope();
    const bool machine = scope == QLatin1String("machine");
    const bool network = traffic.value(QStringLiteral("enabled")).toBool() && (machine || scope == QLatin1String("sources"));
    netAvailable_ = network && (machine ? traffic.value(QStringLiteral("machine")).toBool() : traffic.value(QStringLiteral("agentsKnown")).toBool());
    if (netAvailable_) {
        const double rx = traffic.value(machine ? QStringLiteral("machineRx") : QStringLiteral("agentsRx")).toDouble();
        const double tx = traffic.value(machine ? QStringLiteral("machineTx") : QStringLiteral("agentsTx")).toDouble();
        netDown_ = traffic.value(machine ? QStringLiteral("machineRxText") : QStringLiteral("agentsRxText")).toString();
        netUp_ = traffic.value(machine ? QStringLiteral("machineTxText") : QStringLiteral("agentsTxText")).toString();
        if (rx + tx >= 1000) netLastActive_ = t;
        key += netDown_ + netUp_;
    }
    if (isCharacter()) {
        updateCharacter(snap, t);
        characterReadings_.apply(set, t, strings_);
        key += characterPack_ ? QString::fromStdString(characterPack_->id()) : QString();
        key += costCardNumber_ + characterModel_ + todayText_ + characterReadings_.key();
    }
    const bool changed = key != contentKey_ || static_cast<int>(gauge_.tier()) != tierBefore ||
                         gauge_.title() != titleBefore || !gauge_.isSettled();
    contentKey_ = key;
    if (changed || events) {
        requestFrame();
    } else {
        schedule();
    }
}

// CHARACTERS 7 and DESIGN 2a.6: which character this orb shows (locked, else the fastest live vendor with a pack,
// held 3 s), and the facts its cards float.
void OrbWindow::updateCharacter(const QVariantMap& snap, double time) {
    // CHARACTERS 5, Behavior, Inputs: the phase, wait, idle time, hour and trouble of the orb's agents; the idle time
    // counts from the orb's first reading while no response of its set ended.
    const auto at = snap.value(QStringLiteral("nowMs"));
    const qint64 wall = at.isValid() ? at.toLongLong() : QDateTime::currentMSecsSinceEpoch();
    if (!characterActivity_) characterActivity_.emplace(wall);
    if (characterActivity_->update(AgentFacts::fromAgents(snap.value(QStringLiteral("agents")).toList()))) characterLive_->noteTrouble();
    characterLive_->update(*characterActivity_, time, wall);
    characterLive_->celebratesPeaks = celebratePeaks_;

    std::map<std::string, double> rates;
    const auto vendorRates = snap.value(QStringLiteral("vendorRates")).toMap();
    for (auto it = vendorRates.begin(); it != vendorRates.end(); ++it) rates[it.key().toStdString()] = it.value().toDouble();
    std::shared_ptr<const agentspeed::character::Pack> pack;
    if (characters_) {
        std::optional<std::string> locked;
        if (characterLock_) locked = characterLock_->toStdString();
        if (const auto id = characterSelection_.update(locked, rates, characters_->packs(), time)) {
            pack = characters_->load(QString::fromStdString(*id));
        }
    }
    characterPack_ = pack;
    if (const QString model = snap.value(QStringLiteral("fastestModel")).toString(); !model.isEmpty()) characterModel_ = model;
    const QString today = snap.value(QStringLiteral("todayOutputText")).toString();
    todayText_ = today.isEmpty() || today == QLatin1String("0") ? QString() : today;
    agentCount_ = static_cast<int>(snap.value(QStringLiteral("agents")).toList().size());
    // The cost card: loud while money flows, or while a generating set has no price (shown as –).
    const bool unknown = snap.value(QStringLiteral("costUnknown")).toBool();
    const bool subscriptions = snap.value(QStringLiteral("costSubscriptionOnly")).toBool();
    const QString number = snap.value(QStringLiteral("costNumber")).toString();
    const bool flowing = !subscriptions && std::any_of(number.begin(), number.end(), [](QChar c) { return c.isDigit() && c != QLatin1Char('0'); });
    if (unknown && !agents_.empty()) {
        costCardNumber_ = QStringLiteral("–");
        costCardUnknown_ = true;
        costLastActive_ = time;
    } else if (flowing) {
        costCardNumber_ = number;
        costCardUnknown_ = false;
        costLastActive_ = time;
    } else if (costOpacity_ <= 0.001) {
        costCardNumber_.clear();
    }
    costCardAtLeast_ = flowing && snap.value(QStringLiteral("costPartial")).toBool();
    const bool todayShown = snap.value(QStringLiteral("costTodayRequests")).toLongLong() > 0;
    costTodayAmount_ = todayShown ? snap.value(QStringLiteral("costTodayAmount")).toString() : QString();
    costTodayNumber_ = snap.value(QStringLiteral("costTodayNumber")).toString();
    costTodayAtLeast_ = todayShown && snap.value(QStringLiteral("costTodayAtLeast")).toBool();
    costTodayUnknown_ = todayShown && snap.value(QStringLiteral("costTodayUnknown")).toBool();
    costCardUnit_ = fill(strings_.t(QStringLiteral("cost.unitPerSecond")), {snap.value(QStringLiteral("costSymbol")).toString()});
}

std::optional<double> OrbWindow::signOfLife(double time) const {
    const double duration = style_->signOfLifeDuration();
    if (gauge_.tier() != Tier::Idle || !effects().idleSweep || duration <= 0 || !unavailable_.isEmpty()) return std::nullopt;
    const double cycleStart = std::floor(time / 6) * 6;
    if (cycleStart < gauge_.tierChangedAt() + 2) return std::nullopt;
    const double u = (time - cycleStart) / duration;
    if (u < 0 || u > 1) return std::nullopt;
    return u;
}

double OrbWindow::nextSignOfLife(double time) const {
    if (gauge_.tier() != Tier::Idle || !effects().idleSweep || style_->signOfLifeDuration() <= 0 || !unavailable_.isEmpty()) return -1;
    double start = (std::floor(time / 6) + 1) * 6;
    while (start < gauge_.tierChangedAt() + 2) start += 6;
    return start;
}

Frame OrbWindow::makeFrame(double time, double dt) {
    Frame f;
    f.time = time;
    f.dt = dt;
    f.s = footprint();
    f.center = center();
    f.unit = f.s / 148;
    f.dark = dark();
    f.tokens = Tokens::forDark(f.dark);
    f.effects = effects();
    f.heat = gauge_.heat();
    f.overdrive = gauge_.overdrive();
    f.rawHeat = heat::of(gauge_.value(), gauge_.redline());
    f.rawOverdrive = std::clamp((gauge_.value() - gauge_.redline()) / gauge_.redline(), 0.0, 1.0);
    f.tier = gauge_.tier();
    f.redline = gauge_.redline();
    const double sinceePeak = time - peakStart_;
    const double sweep = sinceePeak >= 0 && sinceePeak < 0.5 && f.effects.celebrate ? led::easeOut(sinceePeak / 0.5) : 1;
    f.displayHeat = f.heat * sweep;
    f.redlineAmount = redline_.value;
    f.activity = activity_.value;
    f.breathPhase = breathPhase_;
    f.breath = f.effects.breathing ? 1 + 0.15 * std::sin(2 * kPi * breathPhase_) : 1;
    const double sinceTier = time - gauge_.tierChangedAt();
    f.flash = f.effects.flash && gauge_.tierRose() && sinceTier >= 0 && sinceTier < 0.4 ? 1 - sinceTier / 0.4 : 0;
    f.auraFlare = flare_.value;
    f.signOfLife = signOfLife(time);
    f.peakAge = sinceePeak >= 0 && sinceePeak < 2.0 ? sinceePeak : -1;
    f.small = diameter_ < 120;
    return f;
}

int OrbWindow::desiredFps(double time, const Frame& f) const {
    const int transition = styleKind_ == StyleKind::Minimal ? 30 : 60;
    if (time - peakStart_ < 2.0 || time - gauge_.tierChangedAt() < 0.5 || time - gauge_.titleChangedAt() < 0.45 || time - valueChangedAt_ < 0.25 ||
        time - hoverChangedAt_ < 0.45 || styleMix(time) < 1) {
        return transition;
    }
    const bool active = f.tier != Tier::Idle;
    const bool envelopes = redline_.settled(f.tier == Tier::Redline ? 1 : 0) && hover_.settled(hovered_ ? 1 : 0) &&
                           activity_.settled(active ? 1 : 0) && valueGlow_.settled(f.tier >= Tier::Boost ? 1 : 0) &&
                           skew_.settled(f.tier >= Tier::Overdrive && f.effects.skew ? 1 : 0);
    const bool waves = !wavePulses_.empty() && time - wavePulses_.back().start < shared::kPulseDuration && style_->sharedWave();
    const bool fading = std::abs(highlight_ - (highlighted_ ? 1.0 : 0.0)) > 0.01;
    const bool motion = !gauge_.isSettled() || !envelopes || flare_.value > 0.02 || style_->isBusy(f) || intelBusy(time) || waves || fading;
    if (effectsLevel_ == 0) return motion ? 30 : 0;
    int fps = style_->ambientFps(f);
    if (motion || f.signOfLife) fps = std::max(fps, 30);
    return fps;
}

void OrbWindow::schedule() {
    if (!isVisible() || !isExposed()) {
        frameTimer_.stop();
        wakeTimer_.stop();
        return;
    }
    const double t = now();
    const int fps = desiredFps(t, makeFrame(t, 0));
    if (fps > 0) {
        // The integer divisor of the refresh rate closest to the class (DESIGN 2a), never above 72. Where OpenGL runs on
        // the CPU every frame costs a core's worth of work, so each class runs at half its rate.
        const int target = renderer_.software() ? std::max(15, fps / 2) : fps;
        double refresh = screen() ? screen()->refreshRate() : 60;
        if (!(refresh > 1)) refresh = 60;
        const double rate = refresh / std::max(1.0, std::round(refresh / target));
        const int interval = std::max(1, static_cast<int>(std::lround(1000.0 / std::min(rate, 72.0))));
        if (!frameTimer_.isActive() || frameTimer_.interval() != interval) frameTimer_.start(interval);
        wakeTimer_.stop();
        return;
    }
    frameTimer_.stop();
    double wake = nextSignOfLife(t);
    if (const double intel = nextIntelWake(t); intel > t && (wake <= t || intel < wake)) wake = intel;
    if (wake > t) wakeTimer_.start(static_cast<int>(std::ceil((wake - t) * 1000)));
}

void OrbWindow::requestFrame() {
    if (isVisible() && isExposed()) update();
}

void OrbWindow::initializeGL() {
    // Without a GL context (an offscreen platform, a broken driver) the orb stays blank instead of crashing.
    glReady_ = context() && context()->isValid() && renderer_.initialize();
    bodyDirty_ = true;
}

void OrbWindow::paintGL() {
    if (glReady_) renderFrame();
}

QImage OrbWindow::snapshot() {
    if (!glReady_) return {};
    makeCurrent();
    const double dpr = devicePixelRatio();
    QOpenGLFramebufferObject fbo(QSize(qCeil(side() * dpr), qCeil(side() * dpr)));
    fbo.bind();
    renderFrame();
    fbo.release();
    QImage image = fbo.toImage();
    doneCurrent();
    return image;
}

void OrbWindow::renderFrame() {
    // Development aid: AGENT_SPEED_ORB_PROFILE=1 prints, every 5 s, the frames drawn and the CPU time of building
    // the scene (springs, the character, the cards) and of submitting it.
    static const bool profile = qEnvironmentVariableIntValue("AGENT_SPEED_ORB_PROFILE") > 0;
    QElapsedTimer profileTimer;
    if (profile) profileTimer.start();
    const double t = now();
    const bool resumed = resumePending_;
    resumePending_ = false;
    const double dt = resumed || lastFrame_ < 0 ? 1.0 / 60 : std::clamp(t - lastFrame_, 0.0, 1.0 / 15);
    lastFrame_ = t;
    const auto e = effects();
    const Tier tier = gauge_.tier();
    const bool active = tier != Tier::Idle;
    if (resumed) {
        gauge_.settle();
        redline_.value = tier == Tier::Redline ? 1 : 0;
        activity_.value = active ? 1 : 0;
        valueGlow_.value = tier >= Tier::Boost ? 1 : 0;
        skew_.value = tier >= Tier::Overdrive && e.skew ? 1 : 0;
        hover_.value = hovered_ ? 1 : 0;
        flare_.value = 0;
    }
    gauge_.step(t);
    redline_.step(tier == Tier::Redline ? 1 : 0, dt, 0.2);
    hover_.step(hovered_ ? 1 : 0, dt, 0.09);
    flare_.step(0, dt, 0.28);
    activity_.step(active ? 1 : 0, dt, 0.18);
    valueGlow_.step(tier >= Tier::Boost ? 1 : 0, dt, 0.22);
    skew_.step(tier >= Tier::Overdrive && e.skew ? 1 : 0, dt, 0.3);
    if (e.breathing) breathPhase_ = std::fmod(breathPhase_ + (0.25 + (1 / 0.7 - 0.25) * gauge_.heat()) * dt, 1.0);
    stepIntel(t, dt);

    Frame f = makeFrame(t, dt);
    f.resumed = resumed;
    while (!wavePulses_.empty() && t - wavePulses_.front().start >= shared::kPulseDuration) wavePulses_.erase(wavePulses_.begin());
    if (resumed) wavePulses_.clear();

    const double dpr = devicePixelRatio();
    const double mix = styleMix(t);
    if (glReady_ && (bodyDirty_ || bodyDark_ != f.dark)) {
        renderer_.setBody(renderBody(diameter_, side(), dpr, f.tokens, blur_, styleKind_), QRectF(0, 0, side(), side()),
                          bodyCrossfade_ && mix < 1);
        bodyDirty_ = false;
        bodyCrossfade_ = false;
        bodyDark_ = f.dark;
    }

    ReadoutContent content;
    content.value = valueText_;
    content.atLeast = atLeast_;
    content.previousValue = previousValue_;
    content.valueChangedAt = valueChangedAt_;
    content.rising = valueRising_;
    content.rolls = e.level > 0 && diameter_ >= 80;
    content.unit = unit_ == QLatin1String("cost") ? fill(strings_.t(QStringLiteral("cost.unitPerSecond")), {costSymbol_}) : strings_.t(QStringLiteral("unit.tokS"));
    content.unitHover = unitHoverAmount_;
    // DESIGN 13: an orb whose selected hosts are all offline says so.
    content.title = unavailable_.isEmpty()                         ? titleText(gauge_.title())
                    : unavailable_ == QLatin1String("hostsOffline") ? strings_.t(QStringLiteral("remote.orb.offline"))
                                                                    : strings_.t(QStringLiteral("source.") + unavailable_);
    content.previousTitle = titleText(gauge_.previousTitle());
    content.titleChangedAt = gauge_.titleChangedAt();
    content.titleHeat = f.heat;
    content.info = info_;
    content.hover = hover_.value;
    content.valueGlow = valueGlow_.value;
    content.skew = skew_.value;
    if (e.jitter && f.redlineAmount > 0.01) {
        if (t - jitterAt_ >= 1.0 / 30) {
            jitterAt_ = t;
            const double amount = led::jitter(f.overdrive) * f.unit * 0.5 * f.redlineAmount;
            jitter_ = QPointF((std::fmod(t * 7919.0, 2.0) - 1) * amount, (std::fmod(t * 104729.0, 2.0) - 1) * amount);
        }
        content.jitter = jitter_;
    }
    content.agents = agents_;
    QString peak = strings_.t(QStringLiteral("peak.new"));
    if (!peak.contains(QLatin1String("PEAK"), Qt::CaseInsensitive)) peak += QStringLiteral(" NEW PEAK");
    content.peakLabel = peak;
    content.intel = intelContent(t);
    const auto split = [](const QString& text) {
        const auto at = text.indexOf(QChar(0x00A0));
        return at < 0 ? std::make_pair(text, QString()) : std::make_pair(text.left(at), text.mid(at + 1));
    };
    content.net.opacity = netOpacity_;
    std::tie(content.net.downNumber, content.net.downUnit) = split(netDown_);
    std::tie(content.net.upNumber, content.net.upUnit) = split(netUp_);
    f.unitText = content.unit;
    const MeasureText measure = [this, dpr](const TextDraw& text) { return renderer_.measure(text, dpr).width; };

    scene_.reset();
    scene_.hoverScale = 1 + 0.03 * hover_.value;
    scene_.bodyMix = mix;
    if (outgoing_ && mix < 1) {
        Frame out = f;
        out.alpha = 1 - mix;
        drawStyle(*outgoing_, out, content, measure);
    }
    if (mix >= 1) outgoing_.reset();
    Frame in = f;
    in.alpha = mix;
    in.resumed = resumed || resumeStyle_;
    resumeStyle_ = false;
    drawStyle(*style_, in, content, measure);
    // Development aid: AGENT_SPEED_ORB_TRACE=1 prints a living character's state once a second (CHARACTERS 5, Behavior).
    static const bool traceCharacter = qEnvironmentVariableIntValue("AGENT_SPEED_ORB_TRACE") == 1;
    if (traceCharacter && t - characterTracedAt_ >= 1) {
        if (const auto* character = dynamic_cast<const CharacterStyle*>(style_.get())) {
            characterTracedAt_ = t;
            qInfo("orb %s: %s", qPrintable(id_), qPrintable(character->behaviorTrace()));
        }
    }
    scene_.alphaScale = 1;
    addBezel(scene_, f);
    highlight_ = highlighted_ ? std::min(1.0, highlight_ + dt / 0.15) : std::max(0.0, highlight_ - dt / 0.15);
    addHighlight(scene_, f);

    const qint64 built = profile ? profileTimer.nsecsElapsed() : 0;
    renderer_.render(scene_, QSizeF(side(), side()), dpr, center(), picture_);
    if (profile) {
        static int frames = 0;
        static qint64 buildNs = 0, renderNs = 0;
        static double since = t;
        ++frames;
        buildNs += built;
        renderNs += profileTimer.nsecsElapsed() - built;
        if (t - since >= 5) {
            qInfo("orb %s: %.1f fps, build %.3f ms, submit %.3f ms per frame", qPrintable(styleKey(styleKind_)), frames / (t - since),
                  static_cast<double>(buildNs) / 1e6 / frames, static_cast<double>(renderNs) / 1e6 / frames);
            frames = 0;
            buildNs = renderNs = 0;
            since = t;
        }
    }
    schedule();
}

void OrbWindow::drawStyle(Style& style, Frame f, const ReadoutContent& content, const MeasureText& measure) {
    if (auto* character = dynamic_cast<CharacterStyle*>(&style)) {
        CharacterContent c;
        c.pack = characterPack_;
        c.noneInstalled = !characters_ || !characters_->hasInstalled();
        c.emptyLabel = strings_.t(QStringLiteral("character.empty"));
        c.readouts = characterReadouts_;
        c.modelName = characterModel_;
        if (c.modelName.isEmpty() && characterPack_ && characters_) c.modelName = characters_->displayName(QString::fromStdString(characterPack_->id()));
        c.title = content.title;
        c.unit = strings_.t(QStringLiteral("unit.tokS"));
        c.peakLabel = content.peakLabel;
        c.unavailable = !unavailable_.isEmpty();
        c.staticValue = c.unavailable ? QStringLiteral("–") : QString();
        c.value = gauge_.value();
        c.level = c.unavailable ? 0 : std::clamp(gauge_.title() + 1, 0, 13);
        c.agents = agents_;
        c.intel = content.intel;
        c.net = content.net;
        c.costGlyph = strings_.t(QStringLiteral("cost.glyph"));
        c.costNumber = costCardNumber_;
        c.costUnit = costCardUnit_;
        c.costAtLeast = costCardAtLeast_;
        c.costUnknown = costCardUnknown_;
        c.costOpacity = costOpacity_;
        c.costTodayGlyph = strings_.t(QStringLiteral("character.cost.today"));
        c.costTodayAmount = costTodayAmount_;
        c.costTodayAtLeast = costTodayAtLeast_;
        c.costTodayUnknown = costTodayUnknown_;
        c.todayLine = todayText_.isEmpty() ? QString() : fill(strings_.t(QStringLiteral("boards.today")), {todayText_});
        c.agentsLine = agentCount_ > 0 ? fill(strings_.t(QStringLiteral("agents.count")), {QString::number(agentCount_)}) : QString();
        if (const auto& latency = characterReadings_.latency(); latency && characterReadouts_.latency) {
            c.latencyGlyph = latency->glyph;
            c.latencyNumber = latency->number;
            c.latencyUnit = latency->unit;
            c.latencyTone = latency->tone;
            c.latencyOpacity = characterReadings_.latencyOpacity();
        }
        // The rows go along even while the card is switched off, so it fades out with them.
        for (const auto& m : characterReadings_.models()) {
            agentspeed::character::ModelRow row;
            row.model = m.model.toStdString();
            if (m.speed >= 0) row.speed = m.speed;
            if (const QColor accent(characters_ ? characters_->vendorAccent(m.vendor) : QString()); accent.isValid()) {
                row.accent = static_cast<std::uint32_t>(accent.rgb() & 0xFFFFFFu);
            }
            c.models.push_back(std::move(row));
        }
        c.modelsOpacity = characterReadouts_.models ? characterReadings_.modelsOpacity() : 0;
        c.modelsMore = strings_.t(QStringLiteral("character.models.more"));
        c.speedUnit = strings_.t(QStringLiteral("unit.tokS"));
        c.quota = characterQuota_.sources;
        c.live = characterLive_;
        c.contentScale = scene_.hoverScale;
        character->setContent(c);
        character->setBackingScale(devicePixelRatio());
    }
    const auto& placement = style.linePlacement();
    if (f.s >= 64) {
        f.linesFit = linesFit(f, placement, content, measure);
        f.readoutShift = readoutShift(f, style.readoutLayout(), placement, content, measure);
    }
    style.step(f);
    scene_.alphaScale = f.alpha;
    if (f.alpha <= 0.002) return;
    if (f.s >= 64) {
        if (style.sharedAura()) shared::addAura(scene_, f);
        if (style.sharedWave() && f.effects.pulses) shared::addPulses(scene_, f, wavePulses_);
        if (style.sharedRays()) shared::addPeakRays(scene_, f);
    }
    style.build(scene_, f);
    style.buildReadout(scene_, f, content, measure);
}

bool OrbWindow::event(QEvent* event) {
    if (event->type() == QEvent::Leave) {
        pointerInside_ = false;
        setHovered(false);
        setUnitHover(false);
        refreshTuck();
    } else if (event->type() == QEvent::Enter) {
        pointerInside_ = true;
        pointerAt_ = static_cast<QEnterEvent*>(event)->position();
        refreshTuck();
    }
    return QOpenGLWindow::event(event);
}

void OrbWindow::exposeEvent(QExposeEvent* event) {
    QOpenGLWindow::exposeEvent(event);
    if (isExposed()) {
        resumePending_ = true;
        requestFrame();
    } else {
        frameTimer_.stop();
        wakeTimer_.stop();
    }
}

void OrbWindow::setHovered(bool hovered) {
    if (hovered == hovered_) return;
    hovered_ = hovered;
    hoverChangedAt_ = now();
    setCursor(hovered ? Qt::OpenHandCursor : Qt::ArrowCursor);
    updateIdle();
    emit hoverChanged(id_, hovered);
    requestFrame();
    refreshTuck();
}

// The unit line (the value without one: `minimal`, orbs below 96 pt), grown to at least 44 × 20 pt: a single click
// toggles tok/s and money.
bool OrbWindow::onUnit(QPointF local) const {
    // A `character` orb keeps tok/s: clicking it does not switch units (DESIGN 2a.6).
    if (isCharacter()) return false;
    const double s = diameter_;
    const auto layout = style_->readoutLayout().at(s);
    const QPointF c = center();
    QRectF area;
    if (layout.unitSize > 0) {
        const double size = std::max(7.0, layout.unitSize * s);
        const double baseline = c.y() + (layout.valueBaseline + layout.unitGap) * s;
        area = QRectF(c.x() - std::max(22.0, 0.14 * s), baseline - 0.75 * size - std::max(0.0, (20 - size) / 2), 2 * std::max(22.0, 0.14 * s),
                      std::max(20.0, size));
    } else {
        const double size = layout.valueSize * s;
        area = QRectF(c.x() - 0.25 * s, c.y() + layout.valueBaseline * s - 0.75 * size, 0.5 * s, size);
    }
    return area.contains(local) && insideDisc(local);
}

void OrbWindow::plateHover(bool hovered) { setHovered(hovered); }

std::optional<QPointF> OrbWindow::pointerLocal() const {
    if (!isCharacter() || clickThrough_ || !shown_ || !isVisible() || (dragging_ && moved_) || ScreenLock::shared().locked()) return std::nullopt;
    // Wayland tells a client where the pointer is only while it is over one of its windows.
    static const bool wayland = QGuiApplication::platformName().startsWith(QLatin1String("wayland"));
    if (wayland) return pointerInside_ ? std::optional<QPointF>(pointerAt_) : std::nullopt;
    const QPoint global = QCursor::pos();
    if (QGuiApplication::screenAt(global) != screen()) return std::nullopt;
    return mapFromGlobal(QPointF(global));
}

// A single click on a living character's orb (CHARACTERS 5, Behavior, `click`): handed to her style once the
// double-click time passed without a second click; the style tells whether it landed on her drawn figure.
void OrbWindow::figureDue() {
    if (const auto press = figureClick_.take(now() + 0.01)) {
        characterLive_->click(QPointF(press->first, press->second));
        requestFrame();
    }
}

void OrbWindow::beginDrag(QPointF global) {
    if (snap_) snap_->stop();
    dragging_ = true;
    moved_ = false;
    pressOnUnit_ = false;
    pressGlobal_ = global;
    pressPosition_ = position();
    pressAt_ = now();
    refreshTuck();
}

void OrbWindow::dragTo(QPointF global) {
    if (!dragging_) return;
    const QPointF delta = global - pressGlobal_;
    if (!moved_ && std::hypot(delta.x(), delta.y()) < 4) return;
    if (!moved_) {
        moved_ = true;
        characterLive_->dragging = true;
        emit dragChanged(id_, true);
    }
    moveDisc(QPointF(pressPosition_ + delta.toPoint()) + center());
}

void OrbWindow::endDrag() {
    if (!dragging_) return;
    dragging_ = false;
    characterLive_->dragging = false;
    stopFollow();
    if (moved_) {
        emit dragChanged(id_, false);
        settle();
    }
    refreshTuck();
}

void OrbWindow::mousePressEvent(QMouseEvent* event) {
    if (!insideDisc(event->position())) {
        event->ignore();
        return;
    }
    if (event->button() == Qt::RightButton) {
        emit menuRequested(id_, event->globalPosition().toPoint());
        return;
    }
    if (event->button() != Qt::LeftButton) return;
    if (snap_) snap_->stop();
    figureClick_.doubleClickInterval = QGuiApplication::styleHints()->mouseDoubleClickInterval() / 1000.0;
    figureClick_.down(now(), event->position().x(), event->position().y(), 1, isCharacter() && !clickThrough_);
    dragging_ = true;
    moved_ = false;
    pressOnUnit_ = onUnit(event->position());
    pressGlobal_ = event->globalPosition();
    pressPosition_ = position();
    pressAt_ = now();
    setCursor(Qt::ClosedHandCursor);
    refreshTuck();
}

void OrbWindow::mouseMoveEvent(QMouseEvent* event) {
    const bool entered = !pointerInside_;
    pointerInside_ = true;
    pointerAt_ = event->position();
    if (entered) refreshTuck();
    if (!dragging_) {
        const bool inside = insideDisc(event->position());
        setHovered(inside);
        const bool unit = inside && !clickThrough_ && onUnit(event->position());
        if (inside) setCursor(unit ? Qt::PointingHandCursor : Qt::OpenHandCursor);
        setUnitHover(unit);
        return;
    }
    const QPointF delta = event->globalPosition() - pressGlobal_;
    if (!moved_ && std::hypot(delta.x(), delta.y()) < 4) return;
    if (!moved_) {
        moved_ = true;
        setUnitHover(false);
        figureClick_.cancel();
        figureTimer_.stop();
        characterLive_->dragging = true;
        emit dragChanged(id_, true);
    }
    moveDisc(QPointF(pressPosition_ + delta.toPoint()) + center());
}

// Within 16 pt of a touching position beside another orb the disc is pulled in (DESIGN 2b Orb to orb), following the
// pointer through a spring; aligned centers show the dashed guide.
void OrbWindow::moveDisc(QPointF raw) {
    std::vector<QLineF> guides;
    const QPointF goal = snapped(raw, false, &guides);
    if (!guide_) guide_ = std::make_unique<AlignGuide>();
    guide_->show(guides, Appearance::instance().dark());
    followTarget_ = goal - center();
    if (follow_.isActive()) return;
    if (std::abs(goal.x() - raw.x()) + std::abs(goal.y() - raw.y()) < 0.5) {
        setPosition(followTarget_.toPoint());
        return;
    }
    followPos_ = QPointF(position());
    followVelocity_ = QPointF();
    followClock_.start();
    follow_.start();
}

// Critically damped (ω = 33 /s, settling in ≈ 0.12 s), so the pull feels magnetic, not sticky.
void OrbWindow::follow() {
    const double dt = std::min(0.05, static_cast<double>(followClock_.restart()) / 1000.0);
    constexpr double w = 33;
    followVelocity_ += (w * w * (followTarget_ - followPos_) - 2 * w * followVelocity_) * dt;
    followPos_ += followVelocity_ * dt;
    const QPointF left = followTarget_ - followPos_;
    if (std::hypot(left.x(), left.y()) < 0.3 && std::hypot(followVelocity_.x(), followVelocity_.y()) < 5) {
        followPos_ = followTarget_;
        follow_.stop();
    }
    setPosition(followPos_.toPoint());
}

void OrbWindow::stopFollow() {
    if (follow_.isActive()) {
        follow_.stop();
        setPosition(followTarget_.toPoint());
    }
    if (guide_) guide_->clear();
}

void OrbWindow::mouseReleaseEvent(QMouseEvent* event) {
    if (event->button() != Qt::LeftButton || !dragging_) return;
    dragging_ = false;
    characterLive_->dragging = false;
    // Where the orb was pulled away from under the pointer, its leaving was not announced while the button was down.
    pointerInside_ = insideDisc(event->position());
    if (!pointerInside_) setHovered(false);
    if (const auto delay = figureClick_.up(now(), event->position().x(), event->position().y(), moved_)) {
        figureTimer_.start(static_cast<int>(std::ceil((std::max(0.01, *delay) + 0.005) * 1000)));
    }
    stopFollow();
    setCursor(hovered_ ? Qt::OpenHandCursor : Qt::ArrowCursor);
    if (moved_) {
        emit dragChanged(id_, false);
        settle();
    } else if (pressOnUnit_ && now() - pressAt_ < 0.5) {
        unitTimer_.start(QGuiApplication::styleHints()->mouseDoubleClickInterval());
    }
    refreshTuck();
}

void OrbWindow::mouseDoubleClickEvent(QMouseEvent* event) {
    unitTimer_.stop();
    figureTimer_.stop();
    figureClick_.down(now(), event->position().x(), event->position().y(), 2);
    if (event->button() == Qt::LeftButton && insideDisc(event->position())) emit dashboardRequested();
}

// DESIGN 2b Creating, placing and snapping: screen edges first (released within 24 pt, a 12 pt margin), then touching
// another orb at a 12 pt gap (pulled in within 16 pt, pushed out of an overlap on release), then alignment of centers
// (within 8 pt, discs within 64 pt), which never pulls a disc off an edge it is docked to.
QPointF OrbWindow::snapped(QPointF c, bool release, std::vector<QLineF>* guides) const {
    const double r = diameter_ / 2;
    const QRectF avail = usableArea(c);
    bool dockX = false, dockY = false;
    if (release) {
        if (c.x() - r - avail.left() < kSnapReach) c.setX(avail.left() + kSnapMargin + r), dockX = true;
        if (avail.right() + 1 - (c.x() + r) < kSnapReach) c.setX(avail.right() + 1 - kSnapMargin - r), dockX = true;
        if (c.y() - r - avail.top() < kSnapReach) c.setY(avail.top() + kSnapMargin + r), dockY = true;
        if (avail.bottom() + 1 - (c.y() + r) < kSnapReach) c.setY(avail.bottom() + 1 - kSnapMargin - r), dockY = true;
    }
    const auto others = neighbors_ ? neighbors_() : std::vector<Disc>{};
    for (const auto& other : others) {
        QPointF v = c - other.center;
        double distance = std::hypot(v.x(), v.y());
        const double want = r + other.radius + kSnapMargin;
        if (std::abs(distance - want) >= 16 && !(release && distance < want)) continue;
        if (distance < 0.01) v = QPointF(1, 0), distance = 1;
        QPointF touch = other.center + v / distance * want;
        // Docked to an edge: keep that coordinate and touch along the other axis.
        if (dockX || dockY) {
            const double dx = dockX ? c.x() - other.center.x() : 0, dy = dockY ? c.y() - other.center.y() : 0;
            if (dockX && std::abs(dx) < want) touch = QPointF(c.x(), other.center.y() + std::copysign(std::sqrt(want * want - dx * dx), v.y() == 0 ? 1.0 : v.y()));
            else if (dockY && std::abs(dy) < want) touch = QPointF(other.center.x() + std::copysign(std::sqrt(want * want - dy * dy), v.x() == 0 ? 1.0 : v.x()), c.y());
            else continue;
        }
        c = touch;
        break;
    }
    std::vector<const Disc*> alignedX, alignedY;
    for (const auto& other : others) {
        const double gap = std::hypot(c.x() - other.center.x(), c.y() - other.center.y()) - r - other.radius;
        if (gap > 64) continue;
        if (!dockX && std::abs(c.x() - other.center.x()) < 8) c.setX(other.center.x()), alignedX.push_back(&other);
        if (!dockY && std::abs(c.y() - other.center.y()) < 8) c.setY(other.center.y()), alignedY.push_back(&other);
    }
    if (guides) {
        // The guide joins the facing edges of two aligned discs (nothing when they touch).
        for (const auto* other : alignedX) {
            const double dy = c.y() - other->center.y(), room = std::abs(dy) - r - other->radius;
            if (std::abs(c.x() - other->center.x()) > 0.5 || room < 2) continue;
            const double sign = dy > 0 ? 1 : -1;
            guides->emplace_back(QPointF(c.x(), other->center.y() + sign * other->radius), QPointF(c.x(), c.y() - sign * r));
        }
        for (const auto* other : alignedY) {
            const double dx = c.x() - other->center.x(), room = std::abs(dx) - r - other->radius;
            if (std::abs(c.y() - other->center.y()) > 0.5 || room < 2) continue;
            const double sign = dx > 0 ? 1 : -1;
            guides->emplace_back(QPointF(other->center.x() + sign * other->radius, c.y()), QPointF(c.x() - sign * r, c.y()));
        }
    }
    if (release) {
        // Never off-screen.
        c.setX(std::clamp(c.x(), avail.left() + r, std::max(avail.left() + r, avail.right() + 1 - r)));
        c.setY(std::clamp(c.y(), avail.top() + r, std::max(avail.top() + r, avail.bottom() + 1 - r)));
    }
    return c;
}

QRectF OrbWindow::usableArea(QPointF at) const {
    const QScreen* display = QGuiApplication::screenAt(at.toPoint());
    return (display ? display : screen())->availableGeometry();
}

// Release springs into place (≈ 0.35 s), then the manager records the position and the edge the drag chose.
void OrbWindow::settle() {
    const QPointF released = discCenter();
    const QPointF goal = snapped(released, true);
    tuckEdge_ = tuck::chosenEdge(released, goal, diameter() / 2, usableArea(released));
    const QPoint target = (goal - center()).toPoint();
    if (target == position()) {
        emit moved(id_);
        return;
    }
    auto* animation = new QVariantAnimation(this);
    animation->setStartValue(position());
    animation->setEndValue(target);
    animation->setDuration(360);
    animation->setEasingCurve(QEasingCurve::OutBack);
    connect(animation, &QVariantAnimation::valueChanged, this, [this](const QVariant& v) { setPosition(v.toPoint()); });
    connect(animation, &QVariantAnimation::finished, this, [this] {
        emit moved(id_);
        refreshTuck();
    });
    snap_ = animation;
    animation->start(QAbstractAnimation::DeleteWhenStopped);
}

// DESIGN 2b Source bezel: a subset orb's rim in equal arcs of its source colors from 12 o'clock with 4° gaps, dashed
// for an unavailable source.
void OrbWindow::addBezel(Scene& scene, const Frame& f) const {
    if (sources_.isEmpty() || isCharacter()) return;
    const double width = std::max(1.0, 0.0105 * f.s);
    const double radius = f.s / 2 - width / 2;
    const int count = static_cast<int>(sources_.size());
    const double gap = count > 1 ? 4.0 : 0.0;
    const double span = 360.0 / count;
    const Rgba unlit = f.tokens.unlitSegment.opacity(2.5);
    for (int i = 0; i < count; ++i) {
        const double start = -90 + span * i + gap / 2;
        const double sweep = span - gap;
        if (!unavailableSources_.contains(sources_[i])) {
            const Rgba tint = Rgba::from(sourceColor(sources_[i]));
            const Rgba color = f.dark ? tint.withAlpha(0.85) : tint.darkened(0.1).withAlpha(0.9);
            scene.add(Instance::bandArc(f.center, radius, width, start, sweep, color, color), Blend::Over);
            continue;
        }
        const double degreesPerPoint = 180 / (kPi * radius);
        const double on = width * 1.2 * degreesPerPoint, period = width * 2.6 * degreesPerPoint;
        for (double a = start; a < start + sweep; a += period) {
            scene.add(Instance::bandArc(f.center, radius, width, a, std::min(on, start + sweep - a), unlit, unlit), Blend::Over);
        }
    }
}

// The Settings highlight: a 2 pt accent ring 4 pt outside the disc at 60 %, fading in over 0.15 s.
void OrbWindow::addHighlight(Scene& scene, const Frame& f) const {
    if (highlight_ <= 0.01) return;
    const Rgba accent = f.dark ? Rgba::hex(0x5B8CFF) : Rgba::hex(0x2F6BFF);
    if (isCharacter()) {
        // The Settings highlight rings her capsule (DESIGN 2a.6).
        const auto box = agentspeed::character::footprint::characterBounds(f.s);
        const QPointF c(f.center.x(), f.center.y() + box.y + box.height / 2);
        const double r = box.width / 2 + 5;
        scene.add(Instance::roundedRect(c, r + 1, box.height / 2 + 6, 0, r + 1, accent.withAlpha(0.6 * highlight_)), Blend::Over);
        scene.add(Instance::roundedRect(c, r - 1, box.height / 2 + 4, 0, r - 1, Rgba{0, 0, 0, 0}), Blend::Over);
        return;
    }
    scene.add(Instance::ring(f.center, f.s / 2 + 5, 2, accent.withAlpha(0.6 * highlight_)), Blend::Over);
}

// DESIGN 2b Accessibility: the orb's label, at most once a second, as its window title.
void OrbWindow::updateLabel() {
    QString label;
    const QString title = titleText(gauge_.title());
    const auto language = strings_.language();
    const QString separator = language == QLatin1String("ja") ? QStringLiteral("、") : language == QLatin1String("en") ? QStringLiteral(", ") : QStringLiteral("，");
    // The money unit reads the number as shown with the currency's name; nothing priced reads as unknown (DESIGN 9).
    // A `character` orb keeps tok/s: its cost has a card of its own (DESIGN 2a.6).
    const bool money = unit_ == QLatin1String("cost") && !isCharacter();
    const QString amount = atLeast_ ? fill(strings_.t(QStringLiteral("a11y.orb.costAtLeast")), {valueText_}) : valueText_;
    const QString currency = strings_.t(QStringLiteral("currency.") + (currency_.isEmpty() ? QStringLiteral("USD") : currency_));
    if (unavailable_ == QLatin1String("hostsOffline")) {
        label = (name_.isEmpty() ? QString() : name_ + separator) + strings_.t(QStringLiteral("remote.orb.offline"));
    } else if (!unavailable_.isEmpty()) {
        label = fill(strings_.t(QStringLiteral("a11y.orb.unavailable")), {name_});
    } else if (money && valueText_ == QStringLiteral("–")) {
        const QString unknown = fill(strings_.t(QStringLiteral("a11y.orb.costUnknown")), {title});
        label = name_.isEmpty() ? unknown : name_ + separator + unknown;
    } else if (money) {
        label = name_.isEmpty() ? fill(strings_.t(QStringLiteral("a11y.orb.cost")), {amount, currency, title})
                                : fill(strings_.t(QStringLiteral("a11y.orb.costNamed")), {name_, amount, currency, title});
    } else if (name_.isEmpty()) {
        label = fill(strings_.t(QStringLiteral("a11y.orb")), {valueText_, title});
    } else {
        label = fill(strings_.t(QStringLiteral("a11y.orb.named")), {name_, valueText_, title});
    }
    // DESIGN 10 Accessibility: while the performance readout is visible, its words join the label.
    if (unavailable_.isEmpty() && intelEnabled() && intelOpacity_ > 0.5) {
        // A `character` orb reads its cards that show, in the column's order (DESIGN 2a.6 Readouts).
        const bool thinking = isCharacter() ? characterReadouts_.thinking && (!characterReadouts_.intelligence || thinkingOpacity_ > 0.5)
                                            : thinkingOpacity_ > 0.5;
        QString sentence;
        if (intelShown_ >= 0 && !intelWords_.isEmpty()) {
            sentence = thinking ? strings_.fmt(QStringLiteral("a11y.orb.intel"), {intelWords_, thinkingText_})
                                : strings_.fmt(QStringLiteral("a11y.orb.intel.only"), {intelWords_});
        } else if (thinking) {
            const QString marker(QChar(0xE000));
            sentence = strings_.fmt(QStringLiteral("a11y.orb.intel"), {marker, thinkingText_})
                           .replace(strings_.fmt(QStringLiteral("a11y.orb.intel.only"), {marker}), strings_.t(QStringLiteral("intel.none")));
        } else {
            sentence = strings_.t(QStringLiteral("intel.none"));
        }
        if (!isCharacter() || characterReadouts_.intelligence || characterReadouts_.thinking) label += separator + sentence;
        // The 首字 row after the 性能 reading, while it shows.
        if (const auto& latency = characterReadings_.latency();
            isCharacter() && characterReadouts_.latency && latency && characterReadings_.latencyOpacity() > 0.5) {
            label += separator + latency->spoken;
        }
    }
    // DESIGN 10 Accessibility: the network rates read as words while the readout shows.
    if (unavailable_.isEmpty() && netAvailable_ && netOpacity_ > 0.5) {
        const auto spoken = [](QString text) {
            text.replace(QChar(0x00A0), QLatin1Char(' '));
            return text.endsWith(QLatin1String("/s")) ? text.chopped(2) : text;
        };
        label += separator + fill(strings_.t(QStringLiteral("a11y.orb.traffic")), {spoken(netDown_), spoken(netUp_)});
    }
    if (isCharacter() && unavailable_.isEmpty() && characterReadouts_.cost && costOpacity_ > 0.5 && !costCardNumber_.isEmpty()) {
        if (costCardUnknown_) {
            label += separator + strings_.t(QStringLiteral("a11y.board.costUnknown"));
        } else {
            const QString shown = costCardAtLeast_ ? fill(strings_.t(QStringLiteral("a11y.orb.costAtLeast")), {costCardNumber_}) : costCardNumber_;
            label += separator + fill(strings_.t(QStringLiteral("a11y.board.cost")), {shown, currency});
        }
    }
    // The 費用 card's 今日 row after the cost reading, whenever it shows.
    if (isCharacter() && unavailable_.isEmpty() && characterReadouts_.cost && !costTodayAmount_.isEmpty()) {
        const QString amount = costTodayNumber_ + QLatin1Char(' ') + currency;
        const QString spoken = costTodayUnknown_ ? strings_.t(QStringLiteral("cost.unknown"))
                               : costTodayAtLeast_ ? fill(strings_.t(QStringLiteral("a11y.orb.costAtLeast")), {amount})
                                                   : amount;
        label += separator + fill(strings_.t(QStringLiteral("a11y.orb.costToday")), {spoken});
    }
    // The models card after the cost: every running model, drawn or not.
    if (isCharacter() && unavailable_.isEmpty() && characterReadouts_.models && characterReadings_.modelsOpacity() > 0.5) {
        if (const QString spoken = characterReadings_.spokenModels(strings_); !spoken.isEmpty()) label += separator + spoken;
    }
    // 額度 last, every source of the card whenever it applies (it has no quiet rule).
    if (isCharacter() && unavailable_.isEmpty() && characterReadouts_.quota && !characterQuota_.spoken.isEmpty()) {
        label += separator + characterQuota_.spoken;
    }
    if (label == labelText_) return;
    labelText_ = label;
    labelAt_ = now();
    setTitle(label);
    QAccessibleEvent event(this, QAccessible::NameChanged);
    QAccessible::updateAccessibility(&event);
}

QString OrbWindow::actionName(const QString& key) const { return strings_.t(key); }

// The application's accessible children are the top-level windows' roots: the orb is its own element.
QAccessibleInterface* OrbWindow::accessibleRoot() const { return QAccessible::queryAccessibleInterface(const_cast<OrbWindow*>(this)); }

void OrbWindow::performAction(const QString& key) {
    if (key == QLatin1String("menu.dashboard")) emit dashboardRequested();
    else if (key == QLatin1String("a11y.orb.showMenu")) emit menuRequested(id_, discCenter().toPoint());
    else if (key == QLatin1String("a11y.orb.toggleUnit")) {
        if (!isCharacter())
            emit editRequested(id_, QStringLiteral("unit"), unit_ == QLatin1String("cost") ? QStringLiteral("tokens") : QStringLiteral("cost"));
    }
    else if (key == QLatin1String("a11y.orb.moveCorner")) emit cornerRequested(id_);
    else if (key == QLatin1String("menu.orb.settings")) emit settingsRequested(id_);
}

}  // namespace orb
