find_package(Qt6 6.5 REQUIRED COMPONENTS Core DBus Gui Network OpenGL WebSockets Widgets Qml Quick QuickControls2)
find_package(PkgConfig REQUIRED)
pkg_check_modules(XCB REQUIRED IMPORTED_TARGET xcb xcb-shape)
qt_standard_project_setup(REQUIRES 6.5)

qt_add_executable(agent-speed
    src/main.cpp
    src/app_state.cpp
    src/appearance.cpp
    src/board/board_store.cpp
    src/board/board_tuck.cpp
    src/board/board_view.cpp
    src/board/board_windows.cpp
    src/flyout.cpp
    src/history_service.cpp
    src/format.cpp
    src/graphics.cpp
    src/heat.cpp
    src/lan/lan_connection.cpp
    src/lan/lan_controller.cpp
    src/lan/lan_discovery.cpp
    src/lan/lan_http_post.cpp
    src/lan/lan_net.cpp
    src/lan/lan_server.cpp
    src/lan/lan_targets.cpp
    src/lan/lan_view.cpp
    src/monitor_worker.cpp
    src/network_service.cpp
    src/catalog.cpp
    src/desktop_accessibility.cpp
    src/characters/character_library.cpp
    src/characters/character_transport.cpp
    src/preferences.cpp
    src/quota/quota_estimate_text.cpp
    src/quota/quota_text.cpp
    src/quota/quota_service.cpp
    src/quota/quota_transport.cpp
    src/quota/quota_view.cpp
    src/quota/quota_worker.cpp
    src/quota/secret_service.cpp
    src/host_dot.cpp
    src/remote_hosts_view.cpp
    src/remote_service.cpp
    src/remote_trace.cpp
    src/source_locations_view.cpp
    src/report/report_account.cpp
    src/report/report_controller.cpp
    src/report/report_delivery.cpp
    src/report/report_http.cpp
    src/report/report_keys.cpp
    src/report/report_preview.cpp
    src/report/report_profile_ui.cpp
    src/report/report_settings.cpp
    src/report/report_socket.cpp
    src/report/report_stream_run.cpp
    src/hero/hero_badge.cpp
    src/hero/hero_item.cpp
    src/hero/hero_library.cpp
    src/hero/hero_painter.cpp
    src/hero/hero_stage.cpp
    src/orb/body.cpp
    src/orb/character/character_activity.cpp
    src/orb/character/character_assets.cpp
    src/orb/character/character_lightning.cpp
    src/orb/character/character_models.cpp
    src/orb/character/character_particles.cpp
    src/orb/character/character_quota.cpp
    src/orb/character/character_quota_card.cpp
    src/orb/character/character_session.cpp
    src/orb/character/character_readings.cpp
    src/orb/character/character_live.cpp
    src/orb/character/character_style.cpp
    src/orb/character/screen_lock.cpp
    src/orb/orb_accessible.cpp
    src/orb/color.cpp
    src/orb/gauge.cpp
    src/orb/idle_fade.cpp
    src/orb/idle_hide.cpp
    src/orb/led_math.cpp
    src/orb/led_style.cpp
    src/orb/liquid_style.cpp
    src/orb/minimal_style.cpp
    src/orb/needle_style.cpp
    src/orb/orb_idle.cpp
    src/orb/orb_window.cpp
    src/orb/align_guide.cpp
    src/orb/preview.cpp
    src/orb/reactor_style.cpp
    src/orb/readout.cpp
    src/orb/renderer.cpp
    src/orb/scene.cpp
    src/orb/shaders.cpp
    src/orb/shared_layers.cpp
    src/orb/style.cpp
    src/orb/x11.cpp
    src/orbs/character_demo.cpp
    src/orbs/name_plate.cpp
    src/orbs/orb_manager.cpp
    src/orbs/orb_views.cpp
    src/orbs/orbs_store.cpp
    src/orbs/size_slider_action.cpp
    src/share/share_backdrop.cpp
    src/share/share_card_item.cpp
    src/share/share_card_painter.cpp
    src/share/share_character.cpp
    src/share/share_content.cpp
    src/share/share_controller.cpp
    src/share/share_export.cpp
    src/share/share_harness.cpp
    src/share/share_menu.cpp
    src/share/share_style.cpp
    src/share/share_type.cpp
    src/strings.cpp
    src/system/system_usage_preview.cpp
    src/system/system_usage_service.cpp
    src/perf_card.cpp
    src/title_themes.cpp
    src/tray_icon.cpp
    src/tuck/edge_handle_accessible.cpp
    src/tuck/edge_handle_look.cpp
    src/tuck/edge_handle_window.cpp
    src/tuck/edge_tuck.cpp
    src/tuck/edge_tuck_core.cpp
    src/tuck/edge_tuck_geometry.cpp
    src/tuck/edge_tuck_motion.cpp
    src/tuck/screen_watch.cpp
)

set(agent_speed_qml
    qml/AboutPage.qml
    qml/ApiPage.qml
    qml/FieldInput.qml
    qml/LinkButton.qml
    qml/ReportConsentWindow.qml
    qml/ReportDevicesWindow.qml
    qml/ReportInviteCard.qml
    qml/ReportPreviewText.qml
    qml/ReportPreviewWindow.qml
    qml/ReportProfileCard.qml
    qml/AgentRow.qml
    qml/Board.qml
    qml/BoardEffects.qml
    qml/BoardsGroup.qml
    qml/CostPage.qml
    qml/CurrencyPicker.qml
    qml/Dashboard.qml
    qml/Dropdown.qml
    qml/EffectsPage.qml
    qml/EffortCapsule.qml
    qml/GeneralPage.qml
    qml/OrbPage.qml
    qml/OrbStylePicker.qml
    qml/PillButton.qml
    qml/RedlineSlider.qml
    qml/Segmented.qml
    qml/SettingsGroup.qml
    qml/SettingsPage.qml
    qml/SettingsRow.qml
    qml/SettingsWindow.qml
    qml/ShareWindow.qml
    qml/SourcesPage.qml
    qml/SummaryCard.qml
    qml/TitleThemesGroup.qml
    qml/TrafficPage.qml
    qml/TrafficSection.qml
    qml/UpdateWindow.qml
    qml/ToggleSwitch.qml
    qml/Format.js
    qml/Gauge.qml
    qml/Glyph.qml
    qml/Hairline.qml
    qml/Heat.js
    qml/History.js
    qml/HistoryChart.qml
    qml/HistoryWindow.qml
    qml/IconButton.qml
    qml/PerfCell.qml
    qml/PerfMeter.qml
    qml/PerfSection.qml
    qml/ModeSection.qml
    qml/UnpricedPopup.qml
    qml/PerfTrend.qml
    qml/LiveChart.qml
    qml/LiveSlot.qml
    qml/PhaseBadge.qml
    qml/ProvisionalDots.qml
    qml/ScoreCard.qml
    qml/SectionHeader.qml
    qml/SourceRow.qml
    qml/Sync.js
    qml/Theme.qml
    qml/lan/LanConfirmDialog.qml
    qml/lan/LanCopyButton.qml
    qml/lan/LanPane.qml
    qml/lan/LanRow.qml
    qml/lan/LanTargetRow.qml
    qml/lan/LanTargetSheet.qml
    qml/remote/FieldError.qml
    qml/remote/HostDot.qml
    qml/remote/HostPickerRows.qml
    qml/remote/HostRow.qml
    qml/remote/RemoteHostMenu.qml
    qml/remote/RemoteHostRow.qml
    qml/remote/RemoteHostSheet.qml
    qml/remote/RemotePage.qml
    qml/remote/RemoveHostDialog.qml
    qml/characters/CharacterReadoutsGroup.qml
    qml/characters/CharacterRow.qml
    qml/characters/CharacterSection.qml
    qml/characters/CharacterSilhouette.qml
    qml/sources/DefaultBadge.qml
    qml/sources/LocationActions.qml
    qml/sources/LocationIcon.qml
    qml/sources/LocationNotice.qml
    qml/sources/LocationRow.qml
    qml/sources/SourceGroup.qml
    qml/sources/SourceToggleRow.qml
    qml/share/ShareButton.qml
    qml/share/ShareCheck.qml
    qml/share/ShareChip.qml
    qml/share/ShareKindsMenu.qml
    qml/share/ShareNavButton.qml
    qml/share/ShareToast.qml
    qml/quota/QuotaBar.qml
    qml/quota/QuotaConfirmDialog.qml
    qml/quota/QuotaFadeText.qml
    qml/quota/QuotaGroupRows.qml
    qml/quota/QuotaInvite.qml
    qml/quota/QuotaKeyField.qml
    qml/quota/QuotaLine.qml
    qml/quota/QuotaLines.qml
    qml/quota/QuotaToggle.qml
    qml/quota/QuotaTooltip.qml
    qml/system/SystemUsageChart.qml
    qml/system/SystemUsageColumn.qml
    qml/system/SystemUsageSection.qml
    qml/Sparkline.js
)
# Serve every file from the module root, so the implicit directory import sees the qmldir (and the Theme singleton).
foreach(file IN LISTS agent_speed_qml)
    get_filename_component(alias "${file}" NAME)
    set_source_files_properties("${file}" PROPERTIES QT_RESOURCE_ALIAS "${alias}")
endforeach()
set_source_files_properties(qml/Theme.qml PROPERTIES QT_QML_SINGLETON_TYPE TRUE)

qt_add_qml_module(agent-speed
    URI AgentSpeed
    VERSION 1.0
    QML_FILES ${agent_speed_qml}
)

qt_add_resources(agent-speed "vehicles"
    PREFIX "/assets"
    BASE "${CMAKE_CURRENT_SOURCE_DIR}/../../spec/assets"
    FILES "${CMAKE_CURRENT_SOURCE_DIR}/../../spec/assets/vehicles.json"
          "${CMAKE_CURRENT_SOURCE_DIR}/../../spec/assets/share-titles.json"
)

qt_add_resources(agent-speed "strings"
    PREFIX "/"
    BASE "${CMAKE_CURRENT_SOURCE_DIR}/../../spec"
    FILES "${CMAKE_CURRENT_SOURCE_DIR}/../../spec/strings.json"
)

qt_add_resources(agent-speed "strings-linux"
    PREFIX "/"
    FILES strings.linux.json
)

target_link_libraries(agent-speed PRIVATE
    agentspeed_core Qt6::Core Qt6::DBus Qt6::Gui Qt6::Network Qt6::OpenGL Qt6::WebSockets Qt6::Widgets Qt6::Qml Qt6::Quick Qt6::QuickControls2 PkgConfig::XCB)
target_include_directories(agent-speed PRIVATE src)
# The release version (a tag v1.6.0 builds 1.6.0); local builds keep the project's.
set(AGENTSPEED_VERSION "${PROJECT_VERSION}" CACHE STRING "The version the app reports")
target_compile_definitions(agent-speed PRIVATE AGENTSPEED_VERSION="${AGENTSPEED_VERSION}")

install(TARGETS agent-speed RUNTIME DESTINATION bin)
install(FILES packaging/agent-speed.desktop DESTINATION share/applications)
install(FILES packaging/agent-speed.svg DESTINATION share/icons/hicolor/scalable/apps)
