-- Migration: Create EmbeddingJobStates table for background job persistence
-- Date: 2026-04-13
-- Description: Stores state for background embedding jobs enabling resume capability

SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;

IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'EmbeddingJobStates')
BEGIN
    CREATE TABLE EmbeddingJobStates (
        -- Primary key
        JobId NVARCHAR(50) NOT NULL PRIMARY KEY,

        -- Job state (0=Pending, 1=Running, 2=Completed, 3=Failed, 4=Paused)
        [State] INT NOT NULL DEFAULT 0,

        -- Timestamps
        CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
        StartedAt DATETIME2 NULL,
        CompletedAt DATETIME2 NULL,
        UpdatedAt DATETIME2 NULL,

        -- Progress tracking
        TotalChunks INT NOT NULL DEFAULT 0,
        CompletedChunks INT NOT NULL DEFAULT 0,
        FailedChunks INT NOT NULL DEFAULT 0,

        -- JSON data for chunks and results
        PendingChunksJson NVARCHAR(MAX) NULL,
        CompletedResultsJson NVARCHAR(MAX) NULL,

        -- Error information
        FailureReason NVARCHAR(MAX) NULL
    );

    -- Indexes for common queries
    CREATE INDEX IX_EmbeddingJobStates_State ON EmbeddingJobStates([State]);
    CREATE INDEX IX_EmbeddingJobStates_CreatedAt ON EmbeddingJobStates(CreatedAt);
    CREATE INDEX IX_EmbeddingJobStates_CompletedAt ON EmbeddingJobStates(CompletedAt) WHERE CompletedAt IS NOT NULL;

    -- Composite index for cleanup queries
    CREATE INDEX IX_EmbeddingJobStates_State_CreatedAt ON EmbeddingJobStates([State], CreatedAt);

    PRINT 'Created EmbeddingJobStates table successfully';
END
ELSE
BEGIN
    PRINT 'EmbeddingJobStates table already exists';
END
GO
