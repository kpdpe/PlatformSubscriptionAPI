using Amazon.Lambda.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Org.BouncyCastle.Security.Certificates;
using ScanPay.DataModel.Model;
using ScanPay.Organization.Model;
using ScanPay.Subscription.Model;
using ScanPay.SubscriptionService;
using ScanPay.Utility.Model;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.Json.JsonSerializer))]

namespace ScanPay.Lambda.CancelAddOnItem
{
    public class Function : BaseLambdaClient
    {
        private const string OperationName = "CancelAddOnItem::FunctionHandler";

        public async Task<object> FunctionHandler(JObject request, ILambdaContext context)
        {
            return await ProxyExecApiAsync<CancelAddOnItemRequest, object>(
                context: context,
                operation: OperationName,
                request: request,
                action: async normalizedRequest =>
                {
                    CancelAddOnItemResponse cancelAddOnItemResponse = null;
                    if (FormatValue.NotNull(normalizedRequest.AddOnItemIDs))
                    {
                        foreach (var addOnItemID in normalizedRequest.AddOnItemIDs)
                        {
                            cancelAddOnItemResponse = await SubscriptionManager.CancelAddOnItemAsync(normalizedRequest.AccountID, normalizedRequest.AddOnItemID, context);
                        }
                    }
                    else
                    {
                        cancelAddOnItemResponse = await SubscriptionManager.CancelAddOnItemAsync(normalizedRequest.AccountID, normalizedRequest.AddOnItemID, context);
                    }
                    return cancelAddOnItemResponse;
                },
                correlationID: GetCorrelationID(request, context),
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "CancelAddOnItem",
                    ["lambda_request_id"] = context?.AwsRequestId ?? "",
                    ["operation"] = OperationName,
                });
        }
    }
}
