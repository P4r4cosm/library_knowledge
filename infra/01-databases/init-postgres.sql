-- ============================================================================
-- Учебная схема PostgreSQL для отработки индексов, EXPLAIN ANALYZE,
-- Materialized Views, триггеров и Transactional Outbox!
-- Выполняется автоматически при первом старте kb-postgres.
-- ============================================================================

CREATE TABLE customers (
    id               BIGSERIAL PRIMARY KEY,
    email            TEXT NOT NULL,
    normalized_email TEXT NOT NULL UNIQUE,
    created_at       TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE orders (
    id          BIGSERIAL PRIMARY KEY,
    customer_id BIGINT NOT NULL REFERENCES customers(id),
    status      TEXT NOT NULL CHECK (status IN ('Pending', 'Paid', 'Cancelled')),
    total       NUMERIC(12, 2) NOT NULL,
    created_at  TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at  TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 1. Составной + покрывающий индекс (INCLUDE) для Index-Only Scan!
CREATE INDEX idx_orders_cust_status_covering
    ON orders (customer_id, status, created_at DESC)
    INCLUDE (total);

-- 2. Таблица Transactional Outbox + крошечный Partial Index только для необработанных строк!
CREATE TABLE outbox_messages (
    id           UUID PRIMARY KEY,
    type         TEXT NOT NULL,
    payload      JSONB NOT NULL,
    created_at   TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    processed_at TIMESTAMPTZ NULL
);

CREATE INDEX idx_outbox_unprocessed
    ON outbox_messages (created_at ASC)
    WHERE processed_at IS NULL;

-- 3. Здоровый технический триггер: авто-обновление updated_at
CREATE OR REPLACE FUNCTION set_updated_at() RETURNS TRIGGER AS $$
BEGIN
    NEW.updated_at := NOW();
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_orders_updated_at
    BEFORE UPDATE ON orders
    FOR EACH ROW EXECUTE FUNCTION set_updated_at();

-- 4. Наполняем 50 000 тестовых заказов, чтобы планы EXPLAIN были как в реальном проде!
INSERT INTO customers (email, normalized_email)
SELECT
    'user' || g || '@example.com',
    'USER' || g || '@EXAMPLE.COM'
FROM generate_series(1, 500) AS g;

INSERT INTO orders (customer_id, status, total, created_at)
SELECT
    (floor(random() * 500) + 1)::BIGINT,
    (ARRAY['Pending', 'Paid', 'Cancelled'])[floor(random() * 3) + 1],
    round((random() * 5000 + 100)::numeric, 2),
    NOW() - (random() * interval '180 days')
FROM generate_series(1, 50000);

ANALYZE customers;
ANALYZE orders;

-- 5. Materialized View для тяжёлого аналитического дашборда + UNIQUE INDEX для REFRESH CONCURRENTLY
CREATE MATERIALIZED VIEW mv_daily_paid_sales AS
SELECT
    date_trunc('day', created_at) AS sales_day,
    COUNT(*)                      AS orders_count,
    SUM(total)                    AS revenue
FROM orders
WHERE status = 'Paid'
GROUP BY 1;

CREATE UNIQUE INDEX ux_mv_daily_paid_sales ON mv_daily_paid_sales (sales_day);

-- ПОПРОБУЙ ВЫПОЛНИТЬ В PSQL / PGADMIN:
-- EXPLAIN (ANALYZE, BUFFERS)
-- SELECT total FROM orders WHERE customer_id = 42 AND status = 'Paid' ORDER BY created_at DESC LIMIT 20;
--
-- REFRESH MATERIALIZED VIEW CONCURRENTLY mv_daily_paid_sales;
