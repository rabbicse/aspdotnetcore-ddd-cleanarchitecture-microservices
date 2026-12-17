//go:build integration

// Package testsupport starts the containers the integration tests need.
package testsupport

import (
	"context"
	"testing"

	"github.com/testcontainers/testcontainers-go"
	tckafka "github.com/testcontainers/testcontainers-go/modules/kafka"
)

// KafkaImage is the image the Testcontainers Kafka module is built for (same wire protocol as compose's apache/kafka).
const KafkaImage = "confluentinc/confluent-local:7.5.0"

// StartKafka starts a single-node KRaft broker and returns its bootstrap addresses.
func StartKafka(t *testing.T) []string {
	t.Helper()
	ctx := context.Background()
	container, err := tckafka.Run(ctx, KafkaImage, tckafka.WithClusterID("realtime-test"))
	testcontainers.CleanupContainer(t, container)
	if err != nil {
		t.Fatalf("start kafka: %v", err)
	}
	brokers, err := container.Brokers(ctx)
	if err != nil {
		t.Fatal(err)
	}
	return brokers
}
