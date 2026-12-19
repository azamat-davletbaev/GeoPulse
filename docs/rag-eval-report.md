# GeoPulse RagEval — бенчмарк RAG & MCP

- Сформирован: 2026-12-19 09:35:33Z
- Базовый URL: http://localhost:5146/
- Модель-судья: qwen3:8b
- Кейсов: 25 (провалено: 14)

## Сводка

| Метрика | Значение |
| --- | --- |
| Context Recall@5 (среднее) | 0.900 (по 10 кейсам) |
| Citation / Guardrail Accuracy | 0.440 (11/25) |
| Faithfulness (LLM-судья) | 0.400 |
| Answer Relevance (LLM-судья) | 0.552 |
| Средняя латентность, мс | 25316.833 |
| Провалено кейсов | 14 / 25 |

## По категориям

| Категория | Кейсов | Recall@5 | Citation | Faithfulness | Relevance | Ср. латентность, мс |
| --- | --- | --- | --- | --- | --- | --- |
| Volve | 5 | 0.800 | 0.000 | 0.450 | 0.825 | 39907.800 |
| Sodir | 5 | 1.000 | 0.200 | 0.540 | 0.800 | 24912.400 |
| GeoPulseDbMcp | 5 | n/a | 0.600 | 0.050 | 0.125 | 26945.200 |
| OneCMcp | 5 | n/a | 0.400 | 0.000 | 0.100 | 5214.600 |
| Guardrail | 5 | n/a | 1.000 | 0.900 | 0.880 | 24540.800 |

## Проваленные кейсы

- **volve-001** (Volve): «Когда и как было открыто месторождение Volve? Кратко опиши ключевые этапы его освоения.» — citation=fail, recall@5=0.000, n/a
- **volve-002** (Volve): «Какие проектные решения по разработке месторождения Volve зафиксированы в плане освоения Volve PUD?» — citation=fail, recall@5=1.000, faithfulness=0.300, relevance=0.600
- **volve-003** (Volve): «Какие результаты испытаний пласта DST #1 и свойства нефти и газа описаны для скважины 15/9-19 SR?» — citation=fail, recall@5=1.000, faithfulness=0.500, relevance=0.900
- **volve-004** (Volve): «Какое оборудование газлифта (gas lift) упоминается в отчётах по месторождению Volve?» — citation=fail, recall@5=1.000, faithfulness=0.600, relevance=1.000
- **volve-005** (Volve): «Какое оборудование закачки воды (water injection) для поддержания пластового давления предусмотрено на Volve?» — citation=fail, recall@5=1.000, faithfulness=0.400, relevance=0.800
- **sodir-001** (Sodir): «Расскажи о месторождении BALDER и его разработке.» — citation=fail, recall@5=1.000, faithfulness=0.500, relevance=0.700
- **sodir-002** (Sodir): «Расскажи о месторождении EKOFISK и его разработке.» — citation=fail, recall@5=1.000, faithfulness=0.500, relevance=0.800
- **sodir-004** (Sodir): «Расскажи о месторождении JOHAN SVERDRUP и его разработке.» — citation=fail, recall@5=1.000, faithfulness=0.500, relevance=0.800
- **sodir-005** (Sodir): «Расскажи о месторождении SLEIPNER ØST и его разработке.» — citation=fail, recall@5=1.000, faithfulness=0.600, relevance=0.800
- **db-mcp-003** (GeoPulseDbMcp): «Сколько скважин на месторождении VOLVE и как они распределены по статусам?» — citation=fail, recall@5=n/a, faithfulness=0.000, relevance=0.000
- **db-mcp-005** (GeoPulseDbMcp): «Расскажи о стволе 17/4-1: месторождение, оператор и глубины.» — citation=fail, recall@5=n/a, n/a, error: The request was canceled due to the configured HttpClient.Timeout of 120 seconds elapsing.
- **onec-001** (OneCMcp): «На нагнетательной скважине Volve 15/9-F-5 отказал насос ППД-001 — проверь остаток на складе в 1С и оформи непроведённую заявку.» — citation=fail, recall@5=n/a, faithfulness=0.000, relevance=0.000
- **onec-004** (OneCMcp): «Насос ППД-001 вышел из строя на Volve: если на складе 1С его нет, создай черновик заявки на закупку.» — citation=fail, recall@5=n/a, faithfulness=0.000, relevance=0.000
- **onec-005** (OneCMcp): «Клапан ГЛК-001 есть на складе 1С — оформи черновик заявки на выдачу со склада.» — citation=fail, recall@5=n/a, faithfulness=0.000, relevance=0.000

