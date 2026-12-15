

{0}------------------------------------------------

## 1 Feature Stores

A feature store is a system that manages the computation, storage and serving of machine learning features. It decouples feature engineering from model training so that the same definitions serve both batch training jobs and online inference.

## 1.1 Why a feature store

Teams that train models from ad-hoc notebooks rediscover the same transformations many times. A feature store turns a transformation into a named, versioned asset with an owner, a freshness contract and a monitored distribution. The most important property is point-in-time correctness: a training row must only see feature values that were available at the moment of the label.

## 1.1.1 Online and offline paths

The offline store holds historical values for training; the online store holds the latest value per entity for low-latency lookups. Both are written by the same pipeline, which is what keeps them consistent.

def get\_features(entity\_id: str) -> dict[str, float]: row = online\_store.lookup("customer", entity\_id) # 1 return {name: row[name] for name in FEATURE\_SET} # 2

## 1.2 Choosing between batch and streaming features

Batch features are recomputed on a schedule, typically hourly or daily. Streaming features update within seconds of an event. Pick batch when the signal changes slowly relative to the decision window, streaming when the freshest value changes the prediction.

{1}------------------------------------------------

| Latency | hours seconds | Sample Book for Converter Tests |
|---------|---------------|---------------------------------|
| Cost    | low high      |                                 |

{2}------------------------------------------------

## 2 Retrieval

Retrieval systems answer a query with the most relevant documents from a corpus. Dense retrieval embeds queries and documents into one vector space; lexical retrieval matches terms. Hybrid systems combine both and often rerank the union with a cross-encoder.

## 2.1 Reciprocal rank fusion

Reciprocal rank fusion assigns each document the sum over rankers of one divided by k plus its rank, with k conventionally sixty. It needs no score calibration between rankers, which is why it is the default way to merge dense and lexical results.

## 2.2 The two-tower model

The two-tower model encodes queries and items with separate networks so item vectors can be precomputed and indexed. Retrieval becomes an approximate nearest neighbour search over the item index, and only the query tower runs at request time.

{3}------------------------------------------------

## Index

batch features, 1.2 feature store, 1 point-in-time correctness, 1.1 reciprocal rank fusion, 2.1 two-tower model, 2.2