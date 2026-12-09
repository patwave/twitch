// Détecteur de visages YuNet (OpenCV Zoo, licence MIT) exécuté avec ONNX Runtime.
#pragma once

#include <cstdint>
#include <memory>
#include <string>
#include <vector>

struct Face {
	float score;
	float x, y, w, h; // boîte, en pixels de l'image donnée à detect()
	float kps[10];    // œil gauche, œil droit (dans l'image), nez, coin gauche, coin droit de la bouche : x, y
};

class YuNet {
public:
	static constexpr int kSize = 640; // le modèle 2023mar a une entrée fixe 640×640

	// Lève std::runtime_error si ONNX Runtime ou le modèle ne se chargent pas.
	explicit YuNet(const std::string &model_path);
	~YuNet();

	// Image BGRA de w×h pixels (w, h ≤ 640), placée en haut à gauche de l'entrée 640×640.
	std::vector<Face> detect(const uint8_t *bgra, int w, int h, int stride, float score_threshold,
				 float nms_iou = 0.3f);

private:
	struct Impl;
	std::unique_ptr<Impl> impl;
};
