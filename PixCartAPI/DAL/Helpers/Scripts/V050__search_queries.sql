CREATE TABLE search_queries (
    id BINARY(16) NOT NULL PRIMARY KEY,
    query VARCHAR(200) NOT NULL,
    normalized VARCHAR(200) NOT NULL,
    user_id BINARY(16) NULL,
    result_count INT NOT NULL DEFAULT 0,
    clicked_product_id BINARY(16) NULL,
    converted BOOLEAN NOT NULL DEFAULT FALSE,
    ip VARCHAR(45) NOT NULL DEFAULT '',
    created_at DATETIME(6) NOT NULL,
    INDEX ix_search_queries_normalized (normalized, created_at),
    INDEX ix_search_queries_created (created_at),
    INDEX ix_search_queries_zero (result_count, created_at)
);
