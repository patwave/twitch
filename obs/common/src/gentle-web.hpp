// Page de contrôle commune de Gentle Stream : un seul fichier (obs/common/web/index.html), intégré au binaire
// de chaque plugin à la compilation (cmake/gentle-web.cmake). Chaque plugin la sert à l'identique ; elle se
// connecte aux deux plugins et n'affiche que ceux qui répondent.

#pragma once

#include <cstddef>

namespace gentle {

// Plages de ports : chaque plugin prend le premier libre de la sienne. La page les parcourt.
constexpr int kFlashGuardPort = 9002; // plage publiée avec Flash Guard 0.1.0
constexpr int kSoundGuardPort = 9020;
constexpr int kPortTries = 10;
constexpr int kSiblingLo = kFlashGuardPort;
constexpr int kSiblingHi = kSoundGuardPort + kPortTries - 1;

const char *web_page();
size_t web_page_size();

} // namespace gentle
