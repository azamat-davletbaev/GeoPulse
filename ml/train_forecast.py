"""Офлайн-обучение Physics-Informed ML-прогноза добычи Volve (CatBoost -> ONNX).

Целевая величина нефти — среднесуточный дебит работающей скважины
q_oil = oil_volume / (on_stream_hrs / 24.0), м³/сут. Месяцы с on_stream_hrs < 120 ч
исключаются из обучающей выборки (это простой/ПРС, а не падение дебита).

Обучаются две модели на одном векторе признаков (float32):
  * oil_forecast.onnx      — прогноз суточного дебита нефти q_oil (м³/сут);
  * watercut_forecast.onnx  — прогноз обводнённости (target = water_cut в [0, 0.995]),
                              из которой суточный дебит воды: q_water = q_oil·wc/(1−wc).

Признаки (канонический порядок, совпадает с .NET ForecastFeatures.Build):
  0 oil_lag_1, 1 oil_lag_2, 2 oil_lag_3, 3 oil_lag_6, 4 water_cut_lag_1,
  5 oil_roll_mean_3, 6 oil_trend, 7 sin_month, 8 cos_month,
  9 cum_oil (накопленная нефть, м³), 10 cum_liquid (накопленная жидкость, м³),
  11 decline_rate_3 (относительный темп падения за 3 мес).
"""

import json
import math
from pathlib import Path

import numpy as np
import pandas as pd
from catboost import CatBoostRegressor

ROOT = Path(__file__).resolve().parents[1]
XLSX = ROOT / "data" / "Volve_Production_data" / "Volve production data.xlsx"
OUT_DIR = ROOT / "src" / "GeoPulse.WebAPI" / "Models"

FEATURES = [
    "oil_lag_1",
    "oil_lag_2",
    "oil_lag_3",
    "oil_lag_6",
    "water_cut_lag_1",
    "oil_roll_mean_3",
    "oil_trend",
    "sin_month",
    "cos_month",
    "cum_oil",
    "cum_liquid",
    "decline_rate_3",
]

HORIZON = 6
EPS = 1e-6
WC_CLIP_MAX = 0.995
MIN_RATE_HRS = 120.0     # порог времени работы для расчёта суточного дебита
OIL_MAPE_MIN_RATE = 5.0  # MAPE считается только по месяцам с дебитом >= 5 м³/сут
WC_MAPE_MIN = 0.01


def water_cut(oil: float, water: float) -> float:
    """Обводнённость: вода / (нефть + вода), при нулевом дебите — 0."""
    total = oil + water
    return 0.0 if total <= EPS else water / total


def daily_rate(volume: float, on_stream_hrs: float) -> float:
    """Среднесуточный дебит работающей скважины; при простое (< 120 ч) — 0."""
    if on_stream_hrs < MIN_RATE_HRS:
        return 0.0
    days = on_stream_hrs / 24.0
    return volume / days if days > EPS else 0.0


def build_features(q_oil, q_water, cum_oil, cum_liquid, target_month, i):
    """Признаки для месяца i по истории q_oil/q_water (индексы 0..i-1)."""
    l1, l2, l3, l6 = q_oil[i - 1], q_oil[i - 2], q_oil[i - 3], q_oil[i - 6]
    wc1 = water_cut(q_oil[i - 1], q_water[i - 1])
    roll3 = (l1 + l2 + l3) / 3.0
    trend = l1 / (roll3 + EPS)
    m = float(target_month)
    sin_m = math.sin(2.0 * math.pi * m / 12.0)
    cos_m = math.cos(2.0 * math.pi * m / 12.0)
    decline = 1.0 - l1 / (q_oil[i - 4] + EPS)
    decline = max(-5.0, min(5.0, decline))
    return [l1, l2, l3, l6, wc1, roll3, trend, sin_m, cos_m,
            float(cum_oil), float(cum_liquid), decline]


def make_model() -> CatBoostRegressor:
    """Параметры против переобучения на небольшом табличном ряде."""
    return CatBoostRegressor(
        depth=5,
        iterations=600,
        learning_rate=0.04,
        loss_function="RMSE",
        l2_leaf_reg=3.0,
        subsample=0.8,
        random_seed=42,
        verbose=0,
    )


def main():
    df = pd.read_excel(XLSX, sheet_name="Daily Production Data")
    df = df[[
        "NPD_WELL_BORE_CODE", "DATEPRD", "ON_STREAM_HRS",
        "BORE_OIL_VOL", "BORE_WAT_VOL", "WELL_TYPE",
    ]].copy()
    df.columns = ["well", "date", "hrs", "oil", "water", "well_type"]
    df["date"] = pd.to_datetime(df["date"])
    df["year"] = df["date"].dt.year
    df["month"] = df["date"].dt.month

    monthly = (
        df.groupby(["well", "year", "month"], as_index=False)
        .agg(oil=("oil", "sum"), water=("water", "sum"), hrs=("hrs", "sum"))
        .sort_values(["well", "year", "month"])
        .reset_index(drop=True)
    )

    # Нагнетательные скважины (WELL_TYPE = WI) исключаем из прогноза добычи.
    well_type = df.groupby("well")["well_type"].agg(lambda s: s.mode().iloc[0])
    producing = {w for w, t in well_type.items() if t == "OP"}
    monthly = monthly[monthly["well"].isin(producing)]

    rows: list[dict] = []
    for well, g in monthly.groupby("well", sort=True):
        g = g.sort_values(["year", "month"]).reset_index(drop=True)
        oil = g["oil"].astype(float).to_numpy()
        water = g["water"].astype(float).to_numpy()
        hrs = g["hrs"].astype(float).to_numpy()
        months = g["month"].astype(int).to_numpy()
        years = g["year"].astype(int).to_numpy()
        n = len(g)

        q_oil = [daily_rate(oil[i], hrs[i]) for i in range(n)]
        q_water = [daily_rate(water[i], hrs[i]) for i in range(n)]

        # Префиксные накопления: cum[i] — сумма за месяцы 0..i-1 (до целевого месяца).
        cum_oil = [0.0]
        cum_liq = [0.0]
        for i in range(n):
            cum_oil.append(cum_oil[-1] + oil[i])
            cum_liq.append(cum_liq[-1] + oil[i] + water[i])

        for i in range(HORIZON, n):
            if hrs[i] < MIN_RATE_HRS or oil[i] <= 0 or q_oil[i - 1] <= EPS:
                continue
            feats = build_features(
                q_oil, q_water, cum_oil[i], cum_liq[i], int(months[i]), i)
            rows.append({
                "well": int(well),
                "year": int(years[i]),
                "month": int(months[i]),
                "oil_rate": float(q_oil[i]),
                "prev_rate": float(q_oil[i - 1]),
                "target_ratio": float(q_oil[i] / q_oil[i - 1]),
                "water_cut": water_cut(float(oil[i]), float(water[i])),
                "hrs": float(hrs[i]),
                "feats": feats,
            })

    if not rows:
        raise RuntimeError("Не удалось построить ни одной обучающей строки — проверьте данные Volve.")

    rows_df = pd.DataFrame(rows).sort_values(["well", "year", "month"]).reset_index(drop=True)

    # Split по времени: holdout — последние 6 месяцев каждой скважины, train — остальное.
    train_idx: list[int] = []
    holdout_idx: list[int] = []
    for _, g in rows_df.groupby("well", sort=False):
        idx = g.index.to_numpy()
        holdout_idx += idx[-HORIZON:].tolist()
        train_idx += idx[:-HORIZON].tolist()

    def to_x(ids):
        return np.array([rows_df.loc[i, "feats"] for i in ids], dtype=np.float32)

    def to_y(ids, col):
        return np.array([rows_df.loc[i, col] for i in ids], dtype=np.float32)

    X_train = to_x(train_idx)
    X_hold = to_x(holdout_idx)
    # Таргет нефти — относительный месячный коэффициент падения q_i/q_{i-1} (безразмерный),
    # чтобы пул разнородных скважин делил единую кривую падения без «прокси размера».
    y_ratio_train = to_y(train_idx, "target_ratio")
    y_ratio_hold = to_y(holdout_idx, "target_ratio")
    y_oil_hold = to_y(holdout_idx, "oil_rate")
    prev_hold = to_y(holdout_idx, "prev_rate")
    y_wc_train = to_y(train_idx, "water_cut")
    y_wc_hold = to_y(holdout_idx, "water_cut")

    oil_model = make_model()
    oil_model.fit(X_train, y_ratio_train)
    wc_model = make_model()
    wc_model.fit(X_train, y_wc_train)

    pred_ratio = oil_model.predict(X_hold)
    pred_oil = prev_hold * pred_ratio  # восстановленный суточный дебит нефти, м³/сут
    pred_wc = np.clip(wc_model.predict(X_hold), 0.0, WC_CLIP_MAX)

    # Качество считаем по стабильным месяцам (on_stream_hrs >= 500), исключая шум частичных
    # месяцев с малым временем работы; при отсутствии таких — по всем месяцам с дебитом >= 5.
    hold_hrs = np.array([rows_df.loc[i, "hrs"] for i in holdout_idx])
    oil_mask = (y_oil_hold > OIL_MAPE_MIN_RATE) & (hold_hrs >= 500.0)
    if not oil_mask.any():
        oil_mask = y_oil_hold > OIL_MAPE_MIN_RATE
    mae_oil = float(np.mean(np.abs(pred_oil[oil_mask] - y_oil_hold[oil_mask])))
    mape_oil = float(np.mean(
        np.abs(pred_oil[oil_mask] - y_oil_hold[oil_mask]) / np.abs(y_oil_hold[oil_mask])) * 100.0
    ) if oil_mask.any() else 0.0
    mae_wc = float(np.mean(np.abs(pred_wc - y_wc_hold)))
    wc_mask = y_wc_hold > WC_MAPE_MIN
    mape_wc = float(np.mean(
        np.abs(pred_wc[wc_mask] - y_wc_hold[wc_mask]) / np.abs(y_wc_hold[wc_mask])) * 100.0
    ) if wc_mask.any() else 0.0

    print(f"holdout: oil-rate MAE={mae_oil:.2f} m3/d, MAPE={mape_oil:.2f}% | "
          f"water_cut MAE={mae_wc:.4f}, MAPE={mape_wc:.2f}% "
          f"({len(holdout_idx)} months, {len(train_idx)} train)")

    # Дообучаем финальные модели на всех данных и экспортируем в ONNX.
    X_all = np.vstack([X_train, X_hold])
    y_ratio_all = np.concatenate([y_ratio_train, y_ratio_hold])
    y_wc_all = np.concatenate([y_wc_train, y_wc_hold])

    oil_final = make_model()
    oil_final.fit(X_all, y_ratio_all)
    wc_final = make_model()
    wc_final.fit(X_all, y_wc_all)

    OUT_DIR.mkdir(parents=True, exist_ok=True)
    oil_onnx = OUT_DIR / "oil_forecast.onnx"
    wc_onnx = OUT_DIR / "watercut_forecast.onnx"
    oil_final.save_model(str(oil_onnx), format="onnx")
    wc_final.save_model(str(wc_onnx), format="onnx")

    metrics = {
        "oilMae": round(mae_oil, 4),
        "oilMape": round(mape_oil, 4),
        "waterCutMae": round(mae_wc, 6),
        "waterCutMape": round(mape_wc, 4),
        "horizonMonths": HORIZON,
        "target": "oil_decline_factor",
        "featureOrder": FEATURES,
        "trainMonths": len(train_idx),
        "holdoutMonths": len(holdout_idx),
    }
    (OUT_DIR / "forecast_metrics.json").write_text(
        json.dumps(metrics, indent=2, ensure_ascii=False), encoding="utf-8")

    # Самопроверка: ONNX-инференс совпадает с CatBoost.
    import onnxruntime as ort

    for name, path, model in (
        ("oil", oil_onnx, oil_final),
        ("watercut", wc_onnx, wc_final),
    ):
        sess = ort.InferenceSession(str(path))
        inp = sess.get_inputs()[0]
        sample = X_all[-HORIZON:]
        onnx_pred = sess.run(None, {inp.name: sample})[0].ravel()
        cb_pred = np.asarray(model.predict(sample), dtype=np.float32)
        diff = np.abs(onnx_pred - cb_pred)
        assert np.allclose(onnx_pred, cb_pred, atol=1e-2, rtol=1e-3), (
            f"{name}: ONNX != CatBoost (max diff {diff.max():.6f})")
        print(f"{name}: input '{inp.name}' {inp.shape}, max|onnx-cb|={diff.max():.6f}")

    assert np.isfinite(oil_final.predict(X_all)).all(), "Прогноз содержит NaN/Inf."
    print("OK: oil_forecast.onnx, watercut_forecast.onnx, forecast_metrics.json созданы.")


if __name__ == "__main__":
    main()
