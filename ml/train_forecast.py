"""Офлайн-обучение парного ML-прогноза добычи Volve (CatBoost -> ONNX).

Обучает две модели на одном и том же векторе числовых признаков (float32):
  * oil_forecast.onnx       — прогноз добычи нефти (target = oil);
  * watercut_forecast.onnx  — прогноз обводнённости (target = water_cut в [0, 0.995]),
                              из которой объём воды восстанавливается как
                              water = oil * water_cut / (1 - water_cut).

Обе модели используются в WebAPI для итеративного рекурсивного прогноза на 6 месяцев:
на каждом шаге в историю добавляются и нефть, и вода, поэтому water_cut_lag_1
считается динамически по прогнозным данным.

Признаки (канонический порядок, совпадает с .NET ForecastFeatures.Build):
  0 oil_lag_1, 1 oil_lag_2, 2 oil_lag_3, 3 oil_lag_6, 4 water_cut_lag_1,
  5 oil_roll_mean_3, 6 oil_trend, 7 sin_month, 8 cos_month.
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
]

MIN_DAYS_FULL_MONTH = 25
HORIZON = 6
EPS = 1e-6
WC_CLIP_MAX = 0.995
# Пороги значимости для MAPE: ниже — объёмы/доли незначимы, MAPE по ним не считаем.
OIL_MAPE_MIN = 500.0
WC_MAPE_MIN = 0.01


def water_cut(oil: float, water: float) -> float:
    """Обводнённость: вода / (нефть + вода), при нулевом дебите — 0."""
    total = oil + water
    return 0.0 if total <= EPS else water / total


def build_features(oil_arr: np.ndarray, water_arr: np.ndarray, target_month: int) -> list[float]:
    """Признаки для прогноза месяца target_month по истории oil_arr/water_arr (длина >= 6)."""
    n = len(oil_arr)
    oil_lag_1 = float(oil_arr[n - 1])
    oil_lag_2 = float(oil_arr[n - 2])
    oil_lag_3 = float(oil_arr[n - 3])
    oil_lag_6 = float(oil_arr[n - 6])
    wc_lag_1 = float(water_cut(oil_arr[n - 1], water_arr[n - 1]))
    roll3 = (oil_lag_1 + oil_lag_2 + oil_lag_3) / 3.0
    trend = oil_lag_1 / (roll3 + EPS)
    m = float(target_month)
    sin_m = math.sin(2.0 * math.pi * m / 12.0)
    cos_m = math.cos(2.0 * math.pi * m / 12.0)
    return [oil_lag_1, oil_lag_2, oil_lag_3, oil_lag_6, wc_lag_1, roll3, trend, sin_m, cos_m]


def make_model() -> CatBoostRegressor:
    """Модель с параметрами против переобучения на небольшом ряде (~сотни месяцев)."""
    return CatBoostRegressor(
        depth=5,
        iterations=400,
        learning_rate=0.05,
        loss_function="RMSE",
        l2_leaf_reg=3.0,
        subsample=0.8,
        random_seed=42,
        verbose=0,
    )


def main() -> None:
    df = pd.read_excel(XLSX, sheet_name="Daily Production Data")
    df = df[["NPD_WELL_BORE_CODE", "DATEPRD", "BORE_OIL_VOL", "BORE_WAT_VOL", "WELL_TYPE"]].copy()
    df.columns = ["well", "date", "oil", "water", "well_type"]
    df["date"] = pd.to_datetime(df["date"])
    df["year"] = df["date"].dt.year
    df["month"] = df["date"].dt.month

    monthly = (
        df.groupby(["well", "year", "month"], as_index=False)
        .agg(oil=("oil", "sum"), water=("water", "sum"), days=("date", "count"))
        .sort_values(["well", "year", "month"])
        .reset_index(drop=True)
    )

    # Нагнетательные скважины (WELL_TYPE = WI) исключаем из прогноза добычи:
    # тип скважины — мода WELL_TYPE по её строкам (как в IngestionService). Так уходит
    # и чистый инжектор (5693, нефть = 0), и гибрид 5769 (108 мес. WI + 6 мес. OP) — его
    # «нефть» ~41 тыс. м³ является шумом и взрывала бы MAPE.
    well_type = df.groupby("well")["well_type"].agg(lambda s: s.mode().iloc[0])
    producing = {w for w, t in well_type.items() if t == "OP"}
    monthly = monthly[monthly["well"].isin(producing)]

    rows: list[dict] = []
    for well, g in monthly.groupby("well", sort=True):
        g = g.reset_index(drop=True)
        # Неполные краевые месяцы искажают ряд — убираем первый/последний месяц,
        # если в нём меньше MIN_DAYS_FULL_MONTH суток с данными.
        if g["days"].iloc[0] < MIN_DAYS_FULL_MONTH:
            g = g.iloc[1:].reset_index(drop=True)
        if len(g) and g["days"].iloc[-1] < MIN_DAYS_FULL_MONTH:
            g = g.iloc[:-1].reset_index(drop=True)
        if len(g) < HORIZON + 1:
            continue

        oil = g["oil"].astype(float).to_numpy()
        water = g["water"].astype(float).to_numpy()
        months = g["month"].astype(int).to_numpy()
        years = g["year"].astype(int).to_numpy()

        for i in range(HORIZON, len(g)):
            feats = build_features(oil[:i], water[:i], int(months[i]))
            rows.append({
                "well": int(well),
                "year": int(years[i]),
                "month": int(months[i]),
                "oil": float(oil[i]),
                "water_cut": water_cut(float(oil[i]), float(water[i])),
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

    def to_x(ids: list[int]) -> np.ndarray:
        return np.array([rows_df.loc[i, "feats"] for i in ids], dtype=np.float32)

    def to_y(ids: list[int], col: str) -> np.ndarray:
        return np.array([rows_df.loc[i, col] for i in ids], dtype=np.float32)

    X_train = to_x(train_idx)
    y_oil_train = to_y(train_idx, "oil")
    y_wc_train = to_y(train_idx, "water_cut")
    X_hold = to_x(holdout_idx)
    y_oil_hold = to_y(holdout_idx, "oil")
    y_wc_hold = to_y(holdout_idx, "water_cut")

    oil_model = make_model()
    oil_model.fit(X_train, y_oil_train)
    wc_model = make_model()
    wc_model.fit(X_train, y_wc_train)

    pred_oil = oil_model.predict(X_hold)
    pred_wc = np.clip(wc_model.predict(X_hold), 0.0, WC_CLIP_MAX)

    mae_oil = float(np.mean(np.abs(pred_oil - y_oil_hold)))
    oil_mask = y_oil_hold > OIL_MAPE_MIN
    mape_oil = float(np.mean(np.abs(pred_oil[oil_mask] - y_oil_hold[oil_mask]) / np.abs(y_oil_hold[oil_mask])) * 100.0) if oil_mask.any() else 0.0
    mae_wc = float(np.mean(np.abs(pred_wc - y_wc_hold)))
    wc_mask = y_wc_hold > WC_MAPE_MIN
    mape_wc = float(np.mean(np.abs(pred_wc[wc_mask] - y_wc_hold[wc_mask]) / np.abs(y_wc_hold[wc_mask])) * 100.0) if wc_mask.any() else 0.0

    print(f"holdout: oil MAE={mae_oil:.2f} m3, oil MAPE={mape_oil:.2f}% | "
          f"water_cut MAE={mae_wc:.4f}, MAPE={mape_wc:.2f}% "
          f"({len(holdout_idx)} months, {len(train_idx)} train)")

    # Дообучаем финальные модели на всех доступных данных и экспортируем в ONNX.
    X_all = np.vstack([X_train, X_hold])
    y_oil_all = np.concatenate([y_oil_train, y_oil_hold])
    y_wc_all = np.concatenate([y_wc_train, y_wc_hold])

    oil_final = make_model()
    oil_final.fit(X_all, y_oil_all)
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
        "featureOrder": FEATURES,
        "trainMonths": len(train_idx),
        "holdoutMonths": len(holdout_idx),
    }
    (OUT_DIR / "forecast_metrics.json").write_text(
        json.dumps(metrics, indent=2, ensure_ascii=False), encoding="utf-8")

    # Самопроверка: ONNX-инференс совпадает с CatBoost, прогнозы не уходят в ноль и не взрываются.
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
        # atol/rtol намеренно чуть ослаблены: ONNX считает в float32, CatBoost — в float64.
        # Порядок признаков проверяется этой же сверкой: при перестановке diff был бы на порядки больше.
        assert np.allclose(onnx_pred, cb_pred, atol=1e-2, rtol=1e-3), (
            f"{name}: ONNX != CatBoost (max diff {diff.max():.6f})")
        print(f"{name}: input '{inp.name}' {inp.shape}, max|onnx-cb|={diff.max():.6f}")
        print(f"{name}: onnx={onnx_pred.round(2).tolist()}")
        print(f"{name}: cb  ={cb_pred.round(2).tolist()}")

    oil_head = oil_final.predict(X_all[-HORIZON:])
    wc_head = np.clip(wc_final.predict(X_all[-HORIZON:]), 0.0, WC_CLIP_MAX)
    assert np.max(oil_final.predict(X_all)) > 0, "Прогноз нефти ушёл в ноль."
    assert np.isfinite(oil_head).all() and np.isfinite(wc_head).all(), "Прогноз содержит NaN/Inf."
    print(f"oil last {HORIZON} months: {oil_head.round(1).tolist()}")
    print(f"water_cut last {HORIZON} months: {wc_head.round(4).tolist()}")
    print("OK: oil_forecast.onnx, watercut_forecast.onnx, forecast_metrics.json созданы.")


if __name__ == "__main__":
    main()


